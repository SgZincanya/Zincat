#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

[assembly: ExportsPlugin(typeof(Zincat.Clothing.Editor.WardrobeBatchPlugin))]
[assembly: ExportsPlugin(typeof(Zincat.Clothing.Editor.WardrobePhysBoneBuildPlugin))]

namespace Zincat.Clothing.Editor
{
    public sealed class WardrobePhysBoneBuildPlugin : Plugin<WardrobePhysBoneBuildPlugin>
    {
        private sealed class BuildState
        {
            internal readonly List<GameObject> TemporaryNodes = new List<GameObject>();
        }

        public override string QualifiedName => "zincat.clothing.punirig-rules";
        public override string DisplayName => "衣服菜单 · PuniRig 动骨联动";

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving).BeforePlugin("com.fermata.modular-rig")
                .Run("准备分件动骨联动", context => WardrobeClassificationWindow.PreparePhysBoneRulesForBuild(
                    context.AvatarRootObject, context.GetState(_ => new BuildState()).TemporaryNodes));

            InPhase(BuildPhase.Optimizing).Run("清理分件动骨联动临时节点", context =>
            {
                foreach (var node in context.GetState(_ => new BuildState()).TemporaryNodes)
                    if (node != null) UnityEngine.Object.DestroyImmediate(node);
            });
        }
    }

    // 只在构建副本上生成控制器，不留下动画文件，不修改原场景。
    public sealed class WardrobeBatchPlugin : Plugin<WardrobeBatchPlugin>
    {
        public override string QualifiedName => "zincat.clothing.batch-control";
        public override string DisplayName => "衣服菜单 · 批量控制";
        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving).BeforePlugin("nadena.dev.modular-avatar")
                .Run("写入换衣同步参数", PrepareOutfitParameters);
            InPhase(BuildPhase.Resolving).BeforePlugin("nadena.dev.modular-avatar")
                .Run("生成分件批量控制", context =>
                {
                    foreach (var marker in context.AvatarRootObject.GetComponentsInChildren<WardrobeGeneratedMenu>(true))
                        Prepare(marker);
                });
        }

        internal static bool IsLegacyOutfitParameters(WardrobeGeneratedSwitch group, ModularAvatarParameters parameters)
        {
            return parameters.parameters?.Count == 1 && parameters.parameters[0].nameOrPrefix == group.ParameterName &&
                !parameters.parameters[0].isPrefix && parameters.parameters[0].syncType == ParameterSyncType.Int;
        }

        private static void PrepareOutfitParameters(BuildContext context)
        {
            var avatar = context.AvatarRootObject;
            var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null) return;
            VRCExpressionParameters generatedParameters = null;
            foreach (var group in avatar.GetComponentsInChildren<WardrobeGeneratedSwitch>(true))
            {
                if (!group.enabled || !group.gameObject.activeSelf || group.AvatarRoot != avatar || !group.IsSeparateCollection ||
                    !group.DirectOutfitToggles || group.UsesMergeMotion || string.IsNullOrEmpty(group.ParameterName) ||
                    group.Entries == null || group.Entries.Count == 0) continue;

                var items = group.Entries.Select(entry => entry?.WearNode != null && entry.WearNode.transform.IsChildOf(avatar.transform)
                    ? entry.WearNode.GetComponent<ModularAvatarMenuItem>() : null).ToArray();
                if (items.Any(item => item == null || item.Control?.parameter?.name != group.ParameterName || item.automaticValue))
                    continue;

                var legacyParameters = group.GetComponent<ModularAvatarParameters>();
                if (legacyParameters != null && IsLegacyOutfitParameters(group, legacyParameters))
                    UnityEngine.Object.DestroyImmediate(legacyParameters);

                var defaultIndex = group.Entries.FindIndex(entry => entry.OutfitRoot == group.DefaultOutfit);
                var defaultItem = items[Math.Max(0, defaultIndex)];
                var previousZero = items.FirstOrDefault(item => item.Control.value == 0);
                if (previousZero != null && previousZero != defaultItem)
                    previousZero.Control.value = defaultItem.Control.value;
                defaultItem.Control.value = 0;
                foreach (var item in items) item.isDefault = item == defaultItem;

                if (generatedParameters == null)
                {
                    var original = descriptor.expressionParameters;
                    if (original == null)
                    {
                        const string sdkDefaults = "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Expressions Menu/DefaultExpressionParameters.asset";
                        original = AssetDatabase.LoadAssetAtPath<VRCExpressionParameters>(sdkDefaults);
                    }
                    generatedParameters = original != null ? UnityEngine.Object.Instantiate(original) :
                        ScriptableObject.CreateInstance<VRCExpressionParameters>();
                    descriptor.expressionParameters = generatedParameters;
                    context.AssetSaver.SaveAsset(generatedParameters);
                }

                var parameters = generatedParameters.parameters ?? Array.Empty<VRCExpressionParameters.Parameter>();
                var parameter = parameters.FirstOrDefault(candidate => candidate != null && candidate.name == group.ParameterName);
                if (parameter == null)
                {
                    parameter = new VRCExpressionParameters.Parameter { name = group.ParameterName, valueType = VRCExpressionParameters.ValueType.Int };
                    generatedParameters.parameters = parameters.Append(parameter).ToArray();
                }
                else if (parameter.valueType != VRCExpressionParameters.ValueType.Int)
                    throw new InvalidOperationException($"衣柜参数「{group.ParameterName}」与现有非 Int 参数重名。");

                parameter.networkSynced = true;
                parameter.saved = items.Any(item => item.isSaved);
                parameter.defaultValue = 0;

                var placeholder = group.PlaceholderOutfit;
                if (group.UsesPlaceholderOutfit && placeholder != null && placeholder.transform.IsChildOf(avatar.transform) &&
                    group.Entries.All(entry => entry.OutfitRoot != placeholder &&
                        (entry.OutfitRoot == null || !entry.OutfitRoot.transform.IsChildOf(placeholder.transform))))
                    placeholder.SetActive(false);
            }
        }

        public static void Prepare(WardrobeGeneratedMenu marker)
        {
            if (marker.BatchControlNode == null) return;
            if (string.IsNullOrEmpty(marker.PartParameterPrefix))
                throw new InvalidOperationException("批量控制缺少参数关联，请重新保存分件菜单。");
            var controller = BuildController(marker);
            var merge = marker.BatchControlNode.AddComponent<ModularAvatarMergeAnimator>();
            merge.animator = controller;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.matchAvatarWriteDefaults = true;
        }

        public static AnimatorController BuildController(WardrobeGeneratedMenu marker)
        {
            var controller = new AnimatorController { name = "衣服批量控制" };
            var command = marker.PartParameterPrefix + "Batch";
            controller.AddParameter(command, AnimatorControllerParameterType.Int);
            controller.AddParameter("IsLocal", AnimatorControllerParameterType.Bool);
            foreach (var slot in marker.Slots)
                controller.AddParameter(marker.PartParameterPrefix + slot.Key, AnimatorControllerParameterType.Bool);
            var machine = new AnimatorStateMachine { name = "批量控制" };
            controller.AddLayer(new AnimatorControllerLayer { name = marker.PartParameterPrefix + "批量控制",
                defaultWeight = 1, stateMachine = machine });
            var idle = machine.AddState("等待");
            idle.writeDefaultValues = false;
            machine.defaultState = idle;
            var count = 2 + (marker.PartPresets?.Count ?? 0);
            for (int i = 0; i < count; i++)
            {
                var state = machine.AddState(i == 0 ? "显示全部分件" : i == 1 ? "隐藏全部分件" : marker.PartPresets[i - 2].Name);
                state.writeDefaultValues = false;
                var driver = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
                driver.localOnly = true;
                foreach (var slot in marker.Slots)
                {
                    bool visible = i == 0 || i >= 2 && marker.PartPresets[i - 2].VisibleKeys.Contains(slot.Key);
                    driver.parameters.Add(new VRC.SDKBase.VRC_AvatarParameterDriver.Parameter
                    {
                        name = marker.PartParameterPrefix + slot.Key,
                        type = VRC.SDKBase.VRC_AvatarParameterDriver.ChangeType.Set,
                        value = visible ? 0 : 1
                    });
                }
                var enter = idle.AddTransition(state);
                enter.hasExitTime = false; enter.duration = 0;
                enter.AddCondition(AnimatorConditionMode.Equals, i + 1, command);
                enter.AddCondition(AnimatorConditionMode.If, 0, "IsLocal");
                // 按钮松开后返回等待，避免按钮保持期间反复覆盖用户操作。
                var exit = state.AddTransition(idle);
                exit.hasExitTime = false; exit.duration = 0;
                exit.AddCondition(AnimatorConditionMode.Equals, 0, command);
            }
            return controller;
        }
    }
}
#endif

#if UNITY_EDITOR
using System;
using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

[assembly: ExportsPlugin(typeof(Zincat.Clothing.Editor.WardrobeMmdCompatibilityPlugin))]

namespace Zincat.Clothing.Editor
{
    public sealed class WardrobeMmdCompatibilityPlugin : Plugin<WardrobeMmdCompatibilityPlugin>
    {
        private const string DummyLayerName = "Modular Avatar: MMD Dummy";
        private const string RelayLayerName = "Modular Avatar: MMD Control";
        private const string BaseLayerName = "MA/RC Base";
        private const string PaddingParameter = "__Zincat/MMD/Padding";
        private const string MaPlugin = "nadena.dev.modular-avatar";

        private sealed class BuildState
        {
            internal bool RetainedPadding;
        }

        public override string QualifiedName => "zincat.clothing.mmd-compatibility";
        public override string DisplayName => "衣柜 · MMD 层兼容";

        protected override void Configure()
        {
            // The SDK runs NDMF Transforming before VRCFury and Optimizing after its upload cleanup.
            InPhase(BuildPhase.Transforming).AfterPlugin(MaPlugin)
                .WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                    sequence.Run("保留 MA 的 MMD 占位层", RetainPadding));
            InPhase(BuildPhase.Optimizing).AfterPlugin(MaPlugin)
                .WithRequiredExtension(typeof(AnimatorServicesContext), sequence =>
                    sequence.Run("校正上传构建的 MMD 层顺序", AlignLayers));
        }

        private static VirtualAnimatorController GetFx(BuildContext context)
        {
            var controllers = context.Extension<AnimatorServicesContext>().ControllerContext.Controllers;
            return controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.FX, out var fx) ? fx : null;
        }

        private static void RetainPadding(BuildContext context)
        {
            var fx = GetFx(context);
            if (fx == null) return;
            var layers = fx.Layers.ToArray();
            if (layers.Length < 4 || layers[2].Name != RelayLayerName ||
                !layers.Any(layer => layer.Name == BaseLayerName)) return;

            var padding = layers.Take(2).Where(layer => layer.Name == DummyLayerName &&
                layer.StateMachine?.DefaultState?.Motion is VirtualClip clip &&
                !clip.GetFloatCurveBindings().Any() && !clip.GetObjectCurveBindings().Any()).ToArray();
            if (padding.Length == 0) return;

            string parameter = PaddingParameter;
            for (int suffix = 1; fx.Parameters.ContainsKey(parameter); suffix++)
                parameter = PaddingParameter + suffix;
            // A constant on an Animator-only parameter keeps the layers through VRCFury's empty-layer cleanup.
            fx.Parameters = fx.Parameters.Add(parameter, new AnimatorControllerParameter
            {
                name = parameter,
                type = AnimatorControllerParameterType.Float
            });
            var motion = VirtualClip.Create("Zincat MMD Padding");
            motion.SetFloatCurve("", typeof(Animator), parameter, AnimationCurve.Constant(0, 1, 0));
            foreach (var layer in padding) layer.StateMachine.DefaultState.Motion = motion;
            context.GetState(_ => new BuildState()).RetainedPadding = true;
        }

        private static void AlignLayers(BuildContext context)
        {
            if (!context.GetState(_ => new BuildState()).RetainedPadding) return;
            var fx = GetFx(context);
            if (fx == null) return;
            var layers = fx.Layers.ToArray();
            if (layers.Length < 4 || !IsDummy(layers[1]) || !IsDummy(layers[2])) return;

            int relayIndex = Array.FindIndex(layers, layer => layer.Name == RelayLayerName);
            int baseIndex = Array.FindIndex(layers, layer => layer.Name == BaseLayerName);
            if (relayIndex < 3 || baseIndex < 3) return;

            // A prepended Defaults layer can displace the relay. Swap with padding and let NDMF remap layer controls.
            (layers[2], layers[relayIndex]) = (layers[relayIndex], layers[2]);
            fx.Layers = layers;
        }

        private static bool IsDummy(VirtualLayer layer)
        {
            return layer.Name == DummyLayerName || layer.Name.StartsWith(DummyLayerName + "_", StringComparison.Ordinal);
        }
    }
}
#endif

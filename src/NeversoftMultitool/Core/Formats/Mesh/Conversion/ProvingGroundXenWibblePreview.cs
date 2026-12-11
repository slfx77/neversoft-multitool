// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Lowers the Bedroom's diffuse scroll and tested additive coverage to the native preview.</summary>
internal static class ProvingGroundXenWibblePreview
{
    private static readonly SceneBlendEquation Modulate = new(
        new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.DestinationColor),
        SceneBlendTerm.Zero, clamp: false);

    // The preview composites against an opaque backing. Source depth and lighting remain in NMT.
    private static readonly SceneBlendState Additive = new(
        new SceneBlendEquation(new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.SourceAlpha),
            SceneBlendTerm.One),
        new SceneBlendEquation(SceneBlendTerm.One, SceneBlendTerm.One));

    private static readonly SceneCurve Offset = new(1, [0f, ProvingGroundXenWibble.Period],
        [0f, -ProvingGroundXenWibble.Period]);

    internal static SceneMaterial Material(RenderMaterial material, SceneTextureBinding binding, ProvingGroundXenWibble wibble)
    {
        var layer = new SceneTextureLayer(SceneTextureLayerRole.BaseColor, binding, SceneTextureSwizzle.Identity,
            Modulate, Modulate, Vector4.One, Vector4.One);
        var source = new SceneMaterialSource(material.BaseColor, true, SceneLightingModel.MetallicRoughness, [layer]);
        var state = new SceneRenderState(Additive,
            new SceneAlphaTest(SceneCompareFunction.GreaterEqual, MathF.BitIncrement(wibble.Threshold), wibble.Reference),
            cull: material.DoubleSided ? SceneCullMode.None : SceneCullMode.Back,
            frontFace: material.DoubleSided ? null : SceneFaceWinding.CounterClockwise);
        return SceneMaterial.FromSource(material.Name, source, state);
    }

    internal static ScenePropertyTrack CreateTrack(int material, ProvingGroundXenWibble wibble)
    {
        // ModelDocument inverts source V, so the sampled offset has the opposite sign.
        var clock = new SceneAnimationClock(wibble.VelocityV, 0f, 0f, ProvingGroundXenWibble.Period, SceneAnimationCycle.Loop);
        return new ScenePropertyTrack(new ScenePropertyTarget(ScenePropertyKind.LayerOffsetV, material, 0), Offset, clock);
    }
}

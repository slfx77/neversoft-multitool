// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps the qualified Project 8 PSP Skinner reset and explicit per-draw overrides.</summary>
/// <remarks>Only the roster portrait adapter calls this policy. Missing depth registers inherit the
/// reset before Skinner in both original Project 8 PSP executables: GE 23=1, DE=7, E7=0.
/// The original reversed-depth GEQUAL maps to LessEqual in the native scene's ordinary depth domain.
/// Raw values remain in PspGeMaterialRenderMetadata; this does not reconstruct GE lighting.</remarks>
internal static class PspProject8PortraitRasterState
{
    private static readonly SceneBlendState SourceOver = new(
        new SceneBlendEquation(new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.SourceAlpha),
            new SceneBlendTerm(Vector4.One, -Vector4.One, SceneBlendInput.SourceAlpha)),
        new SceneBlendEquation(SceneBlendTerm.Zero, SceneBlendTerm.One));

    internal static bool TryCreate(RenderMaterial material, SceneBackFaceLighting? backFaceLighting,
        out SceneRenderState? state, out float? cutoff, out string? reason)
    {
        state = null;
        cutoff = null;
        reason = null;
        if (material.NativeMetadata is not [PspGeMaterialRenderMetadata ge])
        {
            reason = "The Project 8 PSP portrait material has no unique source GE state.";
            return false;
        }
        var raw = ge.State;
        if ((raw.DepthTestEnable ?? 1) != 1 || (raw.DepthFunction ?? 7) != 7 ||
            (raw.DepthWriteDisable ?? 0) != 0)
        {
            reason = "The Project 8 PSP portrait overrides the supported depth test, comparison or writes.";
            return false;
        }
        if (raw.AlphaBlendEnable is not (0 or 1) || raw.AlphaTestEnable is not (0 or 1) ||
            raw.AlphaBlendEnable == 1 && (raw.Blend != 0x32 || material.AlphaMode != ModelAlphaMode.Blend) ||
            raw.AlphaTestEnable == 1 && !PspGeMaterialRenderMetadata.IsPortableAlphaTest(raw.AlphaTest))
        {
            reason = "The Project 8 PSP portrait has an unsupported or undeclared alpha operation.";
            return false;
        }
        if (material.AlphaMode != ModelAlphaMode.Blend)
        {
            state = backFaceLighting is { } lighting ? new SceneRenderState(backFaceLighting: lighting) : null;
            return true;
        }
        cutoff = ge.BoundBlendAlphaCutoff;
        if (material.TextureIndex is null || cutoff is not (> 0 and <= 1))
        {
            reason = "The Project 8 PSP portrait blend requires a bound RGBA source and positive inclusive alpha cutoff.";
            return false;
        }
        state = new SceneRenderState(blend: SourceOver,
            alphaTest: new SceneAlphaTest(SceneCompareFunction.GreaterEqual, (double)cutoff.Value,
                (raw.AlphaTest.GetValueOrDefault() >> 8) & 0xFF),
            depth: new SceneDepthState(true, true, SceneCompareFunction.LessEqual),
            drawOrder: new SceneDrawOrder(0, SceneDrawSort.Authored), backFaceLighting: backFaceLighting);
        return true;
    }
}

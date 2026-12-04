// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the base diffuse projection from the original PS3 park geometry and material bindings.</summary>
internal static class P8Ps3ParkSceneAdapter
{
    internal const string SourceFormat = "Project 8 PS3 park (base diffuse)";

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene, out reason, token);

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out IReadOnlyList<P8Ps3TerrainDraw> lighting, out string? reason, CancellationToken token)
    {
        List<P8Ps3TerrainDraw> draws = [];
        var admitted = PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene,
            out reason, token, draws);
        lighting = admitted ? draws.AsReadOnly() : [];
        return admitted;
    }

    internal static (SceneRenderState State, float Cutoff, bool DoubleSided)? GetSkateShopLightState(
        RenderMaterial material)
    {
        if (!material.Unlit || !material.TextureIndex.HasValue ||
            material.NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata
            {
                UsesAdditiveInspection: true,
                Source: { DiffuseUvSet: 0, DiffuseUvScale: 1f, SamplerRoles: ["m_sampPass0Diffuse"] },
                Shader: { PixelProperties: [var color], RenderState: var state }
            }] || color != material.BaseColor)
        {
            return null;
        }

        var rawReference = (byte)(state[5] >> 24);
        var cutoff = rawReference / 255f;
        var order = (int)BitConverter.UInt32BitsToSingle(state[3]);
        // The PS3 key prefix orders the two materials. Back-to-front approximates the quantized distance within each.
        var renderState = new SceneRenderState(
            blend: SkateShopLightBlend,
            alphaTest: new SceneAlphaTest(SceneCompareFunction.Greater, cutoff, rawReference),
            depth: new SceneDepthState(test: true, write: true, compare: SceneCompareFunction.LessEqual),
            drawOrder: new SceneDrawOrder(0x300 + order, SceneDrawSort.BackToFront));
        // The retail state binder inverts bit 3 before writing RSX cull enable.
        return (renderState, cutoff, (state[1] & 8) != 0);
    }

    private static readonly SceneBlendState SkateShopLightBlend = new(
        new SceneBlendEquation(new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.SourceAlpha),
            SceneBlendTerm.One),
        new SceneBlendEquation(SceneBlendTerm.One, SceneBlendTerm.Zero));

    internal static bool RequiresOpaqueCapture(SharedDocument scene) =>
        scene.SourceFormat == SourceFormat && scene.Materials.Any(static material =>
            material is
            {
                Unlit: true,
                AlphaMode: SceneAlphaMode.Additive,
                RenderState: { Blend: var blend, Depth: { Write: true } }
            } && blend == SkateShopLightBlend);

    internal static string? CheckBaseMaterial(ModelDocument document, int index)
    {
        var material = document.Materials[index];
        if (material.NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata metadata] ||
            document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: true } source)
        {
            return "The park draw requires its original PS3 material.";
        }
        if ((uint)index >= (uint)source.Scene.Materials.Length ||
            source.Scene.Materials[index] is not { P8Ps3Park: not null, Passes: [var pass] } original ||
            metadata.Checksum != original.Checksum)
        {
            return "The park draw requires its original PS3 material.";
        }
        if (original.NextGenPs3?.DiffuseTextureIndex is not { } slot)
        {
            return original.P8Ps3Park.IsShortRecord && pass.TextureChecksum == 0 && !material.TextureIndex.HasValue
                ? null : $"Park material {original.Checksum:X8} has no resolved primary diffuse binding.";
        }
        return (uint)slot < (uint)original.NextGenPs3.TextureChecksums.Count &&
               original.NextGenPs3.TextureChecksums[slot] == pass.TextureChecksum &&
               material.TextureIndex is { } image && (uint)image < (uint)document.Textures.Count &&
               document.Textures[image].NativeChecksum == pass.TextureChecksum && document.Textures[image].PngBytes is { Length: > 0 }
            ? null : $"Park material {original.Checksum:X8} requires original diffuse texture {pass.TextureChecksum:X8}.";
    }
}

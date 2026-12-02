// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the base diffuse projection from the original PS3 park geometry and material bindings.</summary>
internal static class P8Ps3ParkSceneAdapter
{
    internal const string SourceFormat = "Project 8 PS3 park (base diffuse)";

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene, out reason, token);

    internal static bool IsSkateShopLight(RenderMaterial material) =>
        material.TextureIndex.HasValue &&
        material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { Checksum: 0xF9067CA7, Source.IsShortRecord: false } metadata] &&
        metadata.Shader is
        {
            ShaderChecksum: 0xA61354DB,
            TextureChecksums: [0xE893F0D3],
            DiffuseTextureIndex: 0,
            RenderState: [1, 8, 0, 0x43760000, 1, 0, 0, 0, 0, 0, 0, 0]
        };

    /// <summary>Projects the retail Slums sign's alpha reference for its two source-alpha draws.</summary>
    /// <remarks>The fragment writes diffuse alpha with a unit multiplier. The v3 material stores its reference
    /// in word five. The original RSX comparison function still needs a frame capture.</remarks>
    internal static float? GetSlumsSignCutoff(RenderMaterial material) =>
        material.TextureIndex.HasValue && material.BaseColor.W == 1f &&
        material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { Checksum: 0x2531FD0B, Source.IsShortRecord: false } metadata] &&
        metadata.Shader is
        {
            ShaderChecksum: 0x961C0A84,
            TextureChecksums: [0xBFC0CF89, _, _],
            DiffuseTextureIndex: 0,
            RenderState: [8, 5, 0, 0, 0, 0xC8020000, ..]
        }
            ? 200f / 255f
            : null;

    internal static string? CheckBaseMaterial(ModelDocument document, int index)
    {
        var material = document.Materials[index];
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: true } source ||
            (uint)index >= (uint)source.Scene.Materials.Length ||
            source.Scene.Materials[index] is not { P8Ps3Park: not null, Passes: [var pass] } original ||
            material.NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata metadata] || metadata.Checksum != original.Checksum)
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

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

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out IReadOnlyList<P8Ps3TerrainDraw> lighting, out string? reason, CancellationToken token)
    {
        List<P8Ps3TerrainDraw> draws = [];
        var admitted = PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene,
            out reason, token, draws);
        lighting = admitted ? draws.AsReadOnly() : [];
        return admitted;
    }

    internal static bool IsSkateShopLight(RenderMaterial material) =>
        material.TextureIndex.HasValue &&
        material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { UsesAdditiveInspection: true }];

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

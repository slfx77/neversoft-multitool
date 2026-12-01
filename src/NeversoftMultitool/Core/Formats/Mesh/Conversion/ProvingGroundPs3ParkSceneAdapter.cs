// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the original zone terrain and its base textures into the shared model.</summary>
internal static class ProvingGroundPs3ParkSceneAdapter
{
    internal const string SourceFormat = "Proving Ground PS3 level (base diffuse)";
    internal const string PropSourceFormat = "Proving Ground PS3 prop (base diffuse)";

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene, out reason, token);

    internal static bool TryAdaptProp(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, PropSourceFormat, null, null, out scene, out reason, token);

    internal static string? CheckBaseMaterial(ModelDocument document, int index)
    {
        if (document.NativeSource is not XbxSceneNativeSource source ||
            (!source.IsProvingGroundPs3Park && !source.IsProvingGroundPs3Prop) ||
            (uint)index >= (uint)source.Scene.Materials.Length || source.Scene.Materials[index] is not
                { NextGenPs3: { } shader, Passes: [var diffuse] })
        {
            return "The draw requires its original Proving Ground PS3 material.";
        }
        // External texture references and the water shader still display their prepared vertex/material colors.
        // A bound image must always identify the original sampler and decode from an original texture bank.
        var image = document.Materials[index].TextureIndex;
        if (image is null)
        {
            return source.IsProvingGroundPs3Prop && shader.DiffuseTextureIndex.HasValue && diffuse.TextureChecksum != 0
                ? $"Prop material {source.Scene.Materials[index].Checksum:X8} is missing its original diffuse texture."
                : null;
        }
        return shader.DiffuseTextureIndex is { } slot && (uint)slot < (uint)shader.TextureChecksums.Count &&
            shader.TextureChecksums[slot] == diffuse.TextureChecksum && (uint)image.Value < (uint)document.Textures.Count &&
            document.Textures[image.Value].NativeChecksum == diffuse.TextureChecksum &&
            document.Textures[image.Value].PngBytes is { Length: > 0 }
                ? null : $"Material {source.Scene.Materials[index].Checksum:X8} has an unrelated diffuse texture.";
    }
}

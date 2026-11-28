// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Prepares the original Xbox 360 park terrain using its authored first diffuse pass.</summary>
internal static class ThawXenParkSceneAdapter
{
    internal const string SourceFormat = "THAW Xbox 360 park (base diffuse)";

    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, sourceIdentity, SourceFormat, null, null, out scene, out reason, token);

    /// <summary>The strict reader emits one portable pass and retains subsequent Xbox shader slots as metadata.</summary>
    internal static string? CheckBaseMaterial(ModelDocument document, int index)
    {
        var material = document.Materials[index];
        if (document.NativeSource is not XbxSceneNativeSource { IsThawXenPark: true } source ||
            (uint)index >= (uint)source.Scene.Materials.Length || !material.Unlit ||
            source.Scene.Materials[index] is not { ThawXenV3: not null, Passes: [var pass] } original ||
            material.NativeMetadata is not [ThawXenV3MaterialRenderMetadata metadata] || metadata.Checksum != original.Checksum)
        {
            return "The park draw requires its original Xbox 360 base material.";
        }
        if (pass.TextureChecksum == 0 && material.TextureIndex is null)
        {
            return null;
        }
        return pass.TextureChecksum != 0 && material.TextureIndex is { } image &&
               (uint)image < (uint)document.Textures.Count && document.Textures[image].NativeChecksum == pass.TextureChecksum &&
               document.Textures[image] is { PngBytes.Length: > 0, NativePspMipLevels: null }
            ? null : $"Park material {original.Checksum:X8} requires original base texture {pass.TextureChecksum:X8}.";
    }
}

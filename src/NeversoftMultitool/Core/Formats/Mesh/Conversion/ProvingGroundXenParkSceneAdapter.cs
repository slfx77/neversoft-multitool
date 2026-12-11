// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the source-qualified Xbox 360 level and its original base textures into the native preview.</summary>
internal static class ProvingGroundXenParkSceneAdapter
{
    internal const string SourceFormat = "Proving Ground Xbox 360 level (base textures)";
    internal const string PropSourceFormat = "Proving Ground Xbox 360 prop (base textures)";

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token, bool animateWibble = false) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene, out reason, token,
            animateWibble: animateWibble);

    internal static bool TryAdaptProp(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, PropSourceFormat, null, null, out scene, out reason, token);

    internal static string? CheckBaseMaterial(ModelDocument document, int index)
    {
        if (document.NativeSource is not XbxSceneNativeSource source ||
            (!source.IsProvingGroundXenPark && !source.IsProvingGroundXenProp) ||
            (uint)index >= (uint)source.Scene.Materials.Length ||
            source.Scene.Materials[index] is not { NextGenXen: { DiffuseTextureIndex: { } slot } shader, Passes: [{ TextureChecksum: > 0 } diffuse] } ||
            (uint)slot >= (uint)shader.TextureChecksums.Count || shader.TextureChecksums[slot] != diffuse.TextureChecksum ||
            document.Materials[index].TextureIndex is not { } image || (uint)image >= (uint)document.Textures.Count ||
            document.Textures[image].NativeChecksum != diffuse.TextureChecksum ||
            document.Textures[image].PngBytes is not { Length: > 0 })
        {
            return "A Proving Ground Xbox 360 draw lacks its original base texture.";
        }
        return null;
    }
}

// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves the optional, separately owned Xbox PRX collision without falling back to a nearby member.</summary>
internal static class Thug2XbxPackedCollision
{
    /// <summary>Advertises an overlay only when both render layers, both texture banks and exact collision are usable.</summary>
    /// <param name="source">The borrowed selected main occurrence.</param>
    /// <param name="sceneFileName">The caller's selected scene name.</param>
    /// <param name="token">Cancels all admission stages.</param>
    /// <returns>Whether the same normal import can produce the overlay.</returns>
    internal static bool HasSupportedCompanion(ArchiveAssetSource source, string sceneFileName, CancellationToken token)
    {
        try
        {
            if (!TryRead(source, sceneFileName, out var inputs, out _, out _, token) ||
                inputs is not { Sky: { } skyScene, SkyTextures: { } skyTextures }) return false;
            var sky = XbxSceneFile.Parse(skyScene.ReadBytes());
            token.ThrowIfCancellationRequested();
            return sky.TotalTriangles > 0
                && MeshCompanionResolver.BuildXbxSceneTextureProvider(inputs.LevelTextures, token) is not null
                && MeshCompanionResolver.BuildXbxSceneTextureProvider(skyTextures, token) is not null;
        }
        catch (Exception error) when (Thug2XbxLevelComposer.IsOptionalFailure(error)) { return false; }
    }

    /// <summary>Appends only to the exact packed main/sky document after the temporary collision owner has retired.</summary>
    /// <param name="document">The fully prepared render document.</param>
    /// <param name="source">Its borrowed main occurrence.</param>
    /// <param name="sceneFileName">The caller's selected scene name.</param>
    /// <param name="scale">The same coordinate scale used by the render layers.</param>
    /// <param name="token">Cancels before atomic publication.</param>
    /// <returns>Whether a complete overlay was published.</returns>
    internal static bool TryPopulate(ModelDocument document, ArchiveAssetSource source, string sceneFileName,
        float scale, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.XbxScene || document.NativeSource is not XbxSceneNativeSource
                || !TryRead(source, sceneFileName, out var inputs, out var collision, out var companionName, token)
                || inputs is null || collision is null || companionName is null) return false;
            var owners = document.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>().Take(2).ToArray();
            if (owners.Length != 1 || owners[0] != inputs.Metadata) return false;
            return CollisionOverlayResolver.AppendThug2XbxCollision(document,
                LevelParts.Place(collision, source, document, token), companionName, scale, token);
        }
        catch (Exception error) when (Thug2XbxLevelComposer.IsOptionalFailure(error)) { return false; }
    }

    /// <summary>Reads only the manifest-owned collision package and closes it before returning detached geometry.</summary>
    /// <param name="source">The exact main occurrence retained by the caller.</param>
    /// <param name="sceneFileName">The expected selected basename.</param>
    /// <param name="inputs">The borrowed render inputs on success.</param>
    /// <param name="collision">The detached validated collision on success.</param>
    /// <param name="companionName">The exact collision member basename on success.</param>
    /// <param name="token">Cancels lookup, read and validation.</param>
    /// <returns>Whether an unambiguous valid collision exists.</returns>
    private static bool TryRead(ArchiveAssetSource source, string sceneFileName,
        out Thug2XbxLevelComposer.Sources? inputs, out ColScene? collision, out string? companionName, CancellationToken token)
    {
        inputs = null;
        collision = null;
        companionName = null;
        token.ThrowIfCancellationRequested();
        if (!string.Equals(source.EntryName, Path.GetFileName(sceneFileName), StringComparison.OrdinalIgnoreCase)
            || !Thug2XbxPackedParkCatalog.TryResolve(source, out var resolved, token) || resolved is null
            || resolved.Park.CollisionPackagePath is not { } path) return false;
        var sceneBytes = source.ReadBytes();
        token.ThrowIfCancellationRequested();
        string? decodedName = null;
        var decoded = Thug2XbxPrxPackage.Read<ColScene>(path, backend =>
        {
            if (Thug2XbxPackedParkCatalog.FindCollision(resolved.Park, backend, token) is not { } member)
                return null;
            var bytes = member.ReadBytes();
            if (!CollisionOverlayResolver.TryValidateThug2XbxCollision(sceneBytes, bytes, out var parsed, token))
                return null;
            decodedName = member.EntryName;
            return parsed;
        }, token);
        token.ThrowIfCancellationRequested();
        if (decoded is null) return false;
        inputs = Thug2XbxLevelComposer.FromPacked(resolved);
        collision = decoded;
        companionName = decodedName;
        return true;
    }
}

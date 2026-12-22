// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Finds the models that a zone places but does not hold: the letters, tapes and flags that every level shares.</summary>
internal static class Ps2WorldzoneSharedModels
{
    /// <summary>The packages, by the names of the PS2 version.</summary>
    internal static readonly string[] Places = ["pak/multiplayer/multiplayer.pak.ps2", "pak/singleplayer/singleplayer.pak.ps2"];

    /// <summary>Reads the models from the game's shared packages.</summary>
    /// <param name="zone">The zone's own package, in the game's folder or archive.</param>
    /// <param name="models">The models that the zone does not hold.</param>
    /// <param name="retainNativeTextures">Whether the game's own form of the textures is wanted.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The models that were found.</returns>
    internal static List<SharedModel> Read(
        AssetSource zone, IReadOnlyList<Ps2WorldzonePlacedModels.PlacedModel> models, bool retainNativeTextures, CancellationToken token)
    {
        var found = new List<SharedModel>();
        if (models.Count == 0 || Ps2WorldzoneInstall.FromZone(zone, token) is not { } install)
        {
            return found;
        }

        var missing = models.ToList();
        foreach (var place in Places)
        {
            if (missing.Count == 0 || install.Find(place, token) is not { } source)
            {
                continue;
            }

            var package = source.ReadBytes();
            var entries = PakArchive.GetTypedEntries(package);
            var textures = new Lazy<ZoneTextureCatalog?>(() =>
                ZoneTextureCatalog.TryBuild([new ZoneTextureCatalog.ZoneTexSource(place, package, true)], out var catalog,
                    retainNativeTextures)
                    ? catalog
                    : null);
            for (var i = missing.Count - 1; i >= 0; i--)
            {
                if (Ps2WorldzonePlacedModels.FindGeometry(entries, missing[i].Model) is not { } entry ||
                    !Ps2WorldzoneQbObjectResolver.TryReadEntry(package, entry, out var data) || !Ps2GeomFile.IsPakMdl(data))
                {
                    continue;
                }

                found.Add(new SharedModel(missing[i], Ps2GeomFile.ParsePakMdl(data), place, entry.Offset, textures));
                missing.RemoveAt(i);
            }
        }

        return [.. found.OrderBy(static shared => shared.Model.Model, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A model from a shared package.</summary>
    /// <param name="Model">The model and its nodes.</param>
    /// <param name="Scene">Its geometry.</param>
    /// <param name="Package">The package.</param>
    /// <param name="Offset">Where in the package. The model's textures are in front of it.</param>
    /// <param name="PackageTextures">The textures of the package.</param>
    internal sealed record SharedModel(Ps2WorldzonePlacedModels.PlacedModel Model, Ps2GeomScene Scene, string Package, long Offset,
        Lazy<ZoneTextureCatalog?> PackageTextures)
    {
        /// <summary>The name of the textures in front of the model, for the package's catalog.</summary>
        internal string TextureHint => PackageTextures.Value?.FindTextureEntryHintBefore(Package, Offset) ?? Package;
    }
}

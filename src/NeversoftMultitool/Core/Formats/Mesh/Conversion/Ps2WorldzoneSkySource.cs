// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves Santa Monica's streaming sky through the same extracted DATAP or retained WAD.</summary>
internal static class Ps2WorldzoneSkySource
{
    private const string Zone = "worlds/worldzones/z_sm/z_sm.pak.ps2";
    private const string Sky = "skies/default_sky/default_sky.pak.ps2";
    private static readonly uint GeometryKey = QbKey.QbKey.HashLower(@"skies\default_sky\default_sky.geom");
    private static readonly uint TextureKey = QbKey.QbKey.HashLower(@"skies\default_sky\default_sky.tex");

    internal static Ps2WorldzonePreparedSky? TryPrepare(AssetSource worldzone, byte[] zoneBytes,
        WorldzoneTimeOfDay time, float coordinateScale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var sky = Find(worldzone, token);
            if (sky is null)
            {
                return null;
            }
            if (Ps2WorldzoneSkyColour.TryRead(zoneBytes, time, token) is not { } colour)
            {
                return null;
            }
            byte[] bytes;
            using (var input = sky.OpenRead(token))
            {
                bytes = SourceFileRead.ReadToEndBytes(input, Array.MaxLength, token);
            }
            var entries = PakArchive.GetTypedEntries(bytes);
            if (entries.Where(pair => pair.TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash &&
                    (pair.Entry.PakFlags & 1) != 0 && pair.Entry.PakAssetChecksum == GeometryKey &&
                    pair.Entry.PakParentChecksum == TextureKey)
                .Select(static pair => pair.Entry).Take(2).ToArray() is not [var mdl])
            {
                return null;
            }
            var label = sky.EntryName;
            if (!ZoneTextureCatalog.TryBuild([new ZoneTextureCatalog.ZoneTexSource(label, bytes, true)],
                    out var textures, retainNativeTextures: true) || textures is null)
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            var preparation = new Ps2WorldzoneNativePreparation(coordinateScale, textures, token);
            preparation.SetGroupSources(entries, bytes.LongLength);
            if (preparation.GroupOwner(mdl.Offset) is not { } texOffset)
            {
                return null;
            }
            var member = $"{label}::{texOffset:X8}";
            // This streaming .geom preserves a complete CGeomNode tree. An MDL VIF scan loses a
            // sibling, all per-node centres, and three of the four original texture state changes.
            var scene = Ps2GeomFile.Parse(bytes.AsSpan(checked((int)mdl.Offset), checked((int)mdl.Size)).ToArray());
            preparation.Append(scene, $"{mdl.Offset:X8}", [], static _ => null,
                textures.CreateDebugTex0Resolver(member), "sky", mdl.Offset);
            var draws = preparation.CompleteDraws();
            if (draws.Count == 0 || draws.Count != scene.Leaves.Count ||
                draws.Any(draw => draw.Texture is null || draw.TextureResolution.EntryLabel != member))
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            return new Ps2WorldzonePreparedSky(sky.DisplayName, colour, draws);
        }
        catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or OverflowException or NotSupportedException) &&
                                      ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static AssetSource? Find(AssetSource selected, CancellationToken token)
    {
        if (selected is FileSystemAssetSource file)
        {
            var data = Directory.GetParent(file.FileSystemPath)?.Parent?.Parent?.Parent;
            if (data is null || !data.Name.Equals("DATAP", StringComparison.OrdinalIgnoreCase) ||
                !Path.GetRelativePath(data.FullName, file.FileSystemPath).Replace('\\', '/').Equals(Zone,
                    StringComparison.OrdinalIgnoreCase) || (data.Attributes & FileAttributes.ReparsePoint) != 0 ||
                FileSystemAssetSource.FindRelativeFile(data.FullName, Zone) is null)
            {
                return null;
            }
            return FileSystemAssetSource.FindRelativeFile(data.FullName, Sky) is { } path ? new FileSystemAssetSource(path) : null;
        }
        if (selected is not ArchiveAssetSource archive || archive.Backend.Type != ArchiveAssetType.Wad ||
            archive.Backend.FileSystem.Parent is not null ||
            !Path.GetFileName(archive.Backend.ArchivePath).Equals("DATAP.WAD", StringComparison.OrdinalIgnoreCase) ||
            !IsPath(archive.Entry, Zone))
        {
            return null;
        }
        ArchiveEntry? sky = null;
        var matchedZone = false;
        foreach (var entry in archive.Backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (IsPath(entry, Zone))
            {
                if (matchedZone || !ReferenceEquals(archive.Entry, entry) || entry.IsCompressed || entry.Size <= 0)
                {
                    return null;
                }
                matchedZone = true;
            }
            else if (IsPath(entry, Sky))
            {
                if (sky is not null || entry.IsCompressed || entry.Size <= 0)
                {
                    return null;
                }
                sky = entry;
            }
        }
        return matchedZone && sky is not null ? new ArchiveAssetSource(archive.Backend, sky) : null;
    }

    private static bool IsPath(ArchiveEntry entry, string path) =>
        entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase);
}

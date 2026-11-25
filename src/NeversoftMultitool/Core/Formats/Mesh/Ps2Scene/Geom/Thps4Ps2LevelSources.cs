// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>The original main, sky and editor shell for one THPS4 PS2 level.</summary>
internal sealed record Thps4Ps2LevelSources(
    Thps4Ps2LevelManifest.Entry Definition, AssetSource Main, AssetSource? Sky, AssetSource? Shell,
    ArchiveAssetSource? TexturePackage)
{
    internal sealed record Textures(byte[]? Main, byte[]? Sky, byte[]? Shell);

    internal static Thps4Ps2LevelSources FromLoose(Thps4Ps2LevelManifest.Resolved level, AssetSource main) =>
        new(level.ManifestEntry, main,
            level.SkyScenePath is { } sky ? new FileSystemAssetSource(sky) : null,
            level.OuterShellScenePath is { } shell ? new FileSystemAssetSource(shell) : null, null);

    /// <summary>Resolves only a unique main occurrence in its own root SKATE4.WAD.</summary>
    internal static Thps4Ps2LevelSources? FromArchive(ArchiveAssetSource main, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var backend = main.Backend;
        if (backend.Type != ArchiveAssetType.Wad || backend.FileSystem.NestingDepth != 0
            || !Path.GetFileName(backend.ArchivePath).Equals("SKATE4.WAD", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = main.Entry.FullName.Replace('\\', '/').Trim('/').Split('/');
        if (parts.Length != 3 || !parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
            || !parts[2].Equals(parts[1] + ".geom.ps2", StringComparison.OrdinalIgnoreCase)) return null;

        try
        {
            if (!ReferenceEquals(Find(backend.Entries, string.Join('/', parts), token), main.Entry)
                || Find(backend.Entries, "scripts/levels.qb", token) is not { } manifest) return null;
            using var stream = backend.FileSystem.OpenRead(manifest, token);
            var qb = QbFile.Parse(stream, manifest.Name, token, QbDialect.Thps4);
            if (!Thps4PcLevelManifest.TryParse(qb, out var entries)
                || !entries.TryGetValue(parts[1], out var entry)
                || entries.Values.Select(e => e.StructureName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
                return null;
            var sky = Scene(entry.SkyName);
            var shell = Scene(entry.OuterShellName);
            if (entry.SkyName != null && sky == null || entry.OuterShellName != null && shell == null) return null;
            var package = entry.ScenePre != null ? Find(backend.Entries, "pre/" + entry.ScenePre, token) : null;
            var definition = new Thps4Ps2LevelManifest.Entry(entry.StructureName, entry.LevelName, entry.SkyName, entry.OuterShellName);
            return new(definition, main, sky, shell, package == null ? null : new ArchiveAssetSource(backend, package));

            ArchiveAssetSource? Scene(string? stem) => stem != null
                && Find(backend.Entries, $"levels/{stem}/{stem}.geom.ps2", token) is { } found
                ? new ArchiveAssetSource(backend, found) : null;
        }
        catch (Exception ex) when (IsInputFailure(ex)) { return null; }
    }

    /// <summary>Loads the dictionaries from the one scene PRE selected by load_level's scnpre argument.</summary>
    internal Textures ReadPackedTextures(bool includeMain, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (TexturePackage == null) return new(null, null, null);
        try
        {
            // Read the PRE directory once through the root WAD's borrowed cursor. Only the requested
            // dictionary payloads are materialized. The root filesystem belongs to the caller.
            using var stream = TexturePackage.OpenRead(token);
            if (!CompressedPreArchive.IsCompressedPre(stream)) return new(null, null, null);
            var entries = CompressedPreArchive.GetFileList(stream);
            return new(includeMain ? Read(Definition.LevelName) : null, Read(Definition.SkyName), Read(Definition.OuterShellName));

            byte[]? Read(string? stem)
            {
                token.ThrowIfCancellationRequested();
                if (stem is null) return null;
                try
                {
                    var entry = Find(entries, $"levels/{stem}/{stem}.tex.ps2", token, admitCompressed: true);
                    if (entry == null || entry.Size > Array.MaxLength
                        || entry.IsCompressed && entry.Size > 9L * entry.CompressedSize) return null;
                    var storedSize = ArchiveEntryDecoder.GetStoredSize(ArchiveAssetType.CompressedPre, entry);
                    var stored = new byte[checked((int)storedSize)];
                    stream.Position = entry.Offset;
                    stream.ReadExactly(stored);
                    token.ThrowIfCancellationRequested();
                    var bytes = ArchiveEntryDecoder.Decode(ArchiveAssetType.CompressedPre, entry, stored);
                    token.ThrowIfCancellationRequested();
                    return bytes;
                }
                catch (Exception ex) when (IsInputFailure(ex)) { return null; }
            }
        }
        catch (Exception ex) when (IsInputFailure(ex)) { return new(null, null, null); }
    }

    private static ArchiveEntry? Find(IReadOnlyList<ArchiveEntry> entries, string path, CancellationToken token,
        bool admitCompressed = false)
    {
        ArchiveEntry? match = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.Replace('\\', '/').Trim('/').Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = entry;
        }
        // On a WAD the compressed bit means NO_WAD, an external-file reference.
        return match is { Size: > 0 } && (admitCompressed || !match.IsCompressed) ? match : null;
    }

    internal static bool IsInputFailure(Exception ex) =>
        ArchiveFileSystem.IsUnmarkedInputFailure(ex) && ex is IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or OverflowException or FormatException
            or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or NotSupportedException;
}

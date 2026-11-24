// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

internal static class ThpsPsxLevelInstall
{
    internal const string DiscName = "CD.WAD";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static string? FindExecutable(string directory)
    {
        var first = FileSystemAssetSource.FindRelativeFile(directory, ThpsPsxLevelCatalog.Thps1ExecutableName);
        var second = FileSystemAssetSource.FindRelativeFile(directory, ThpsPsxLevelCatalog.Thps2ExecutableName);
        if (first is not null && second is not null) return null;
        return first ?? second;
    }

    internal static IReadOnlyList<ThpsPsxLevelCatalog.Entry> ReadCatalog(string executable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(executable);
        if (input.Length > 4 * 1024 * 1024) return [];
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return ThpsPsxLevelCatalog.Read(data, Path.GetFileName(executable));
    }

    internal static string? FindLoose(string install, ThpsPsxLevelCatalog.Entry level)
    {
        return FileSystemAssetSource.FindRelativeFile(install, "CD/" + level.GeometryFile) ??
               FileSystemAssetSource.FindRelativeFile(install, level.GeometryFile);
    }

    internal static ArchiveAssetSource? FindMember(ArchiveAssetBackend? disc, ThpsPsxLevelCatalog.Entry level)
        => FindDiscMember(disc, level.GeometryFile);

    internal static ArchiveAssetSource? FindDiscMember(ArchiveAssetBackend? disc, string basename)
    {
        if (disc is not { Type: ArchiveAssetType.Wad } || disc.FileSystem.Parent is not null ||
            !Names.Equals(Path.GetFileName(disc.ArchivePath), DiscName) || basename.Length == 0 ||
            basename.Contains('/') || basename.Contains('\\')) return null;
        var matches = disc.FindAllByName(basename).Where(entry => Names.Equals(entry.FullName, basename))
            .Take(3).ToArray();
        if (matches.Length == 1) return new ArchiveAssetSource(disc, matches[0]);

        // US CD.HED lists the Downhill Jam menu photo at 0x519000 and 0x54F000.
        // Equal artwork is interchangeable; keep ambiguous park geometry and conflicting photos unresolved.
        if (matches.Length != 2 || !Names.Equals(basename, "levsel4.bmp") ||
            matches[0].Size is <= 0 or > 1024 * 1024 || matches[0].Size != matches[1].Size) return null;
        var first = disc.ReadEntryBytes(matches[0]);
        var second = disc.ReadEntryBytes(matches[1]);
        return first.LongLength == matches[0].Size && first.AsSpan().SequenceEqual(second)
            ? new ArchiveAssetSource(disc, matches[0]) : null;
    }
}

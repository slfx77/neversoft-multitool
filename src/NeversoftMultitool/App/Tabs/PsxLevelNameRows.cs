// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool;

/// <summary>Labels PlayStation level rows with the in-game name their disc's executable gives the level.</summary>
/// <remarks>
///     The label only names the row. It does not make the row one of the fixed THPS parks, so preview and export of
///     the original file are unchanged.
/// </remarks>
internal static class PsxLevelNameRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Names every level geometry row whose disc executable lists it, reading each executable once.</summary>
    /// <param name="rows">Scanned rows from loose folders or a disc's CD.WAD.</param>
    /// <param name="token">Cancels between rows.</param>
    internal static void Apply(IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        var installs = new Dictionary<string, IReadOnlyList<PsxLevelName>>(Paths);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row is not { IsPsx: true, PsxIsSuperModel: false, ThpsPsxLevel: null, PsxLevelName: null })
            {
                continue;
            }
            foreach (var install in Installs(row))
            {
                if (!installs.TryGetValue(install, out var names))
                {
                    names = Read(install, token);
                    installs.Add(install, names);
                }
                if (ThpsPsxLevelCatalog.TryMatchName(names, row.FileName, out var name))
                {
                    row.PsxLevelName = name;
                    break;
                }
            }
        }
    }

    /// <summary>The folders that may hold this row's disc executable.</summary>
    /// <remarks>
    ///     A loose file sits in the disc root or in the CD folder an extracted CD.WAD leaves beside the executable.
    ///     An archive member counts only at the root of a disc's own CD.WAD.
    /// </remarks>
    private static IEnumerable<string> Installs(MeshFileEntry row)
    {
        if (row.Source is ArchiveAssetSource archive)
        {
            if (archive.Backend is { Type: ArchiveAssetType.Wad, FileSystem.Parent: null } disc &&
                Names.Equals(Path.GetFileName(disc.ArchivePath), ThpsPsxLevelInstall.DiscName) &&
                string.IsNullOrEmpty(archive.Entry.Directory) &&
                Path.GetDirectoryName(Path.GetFullPath(disc.ArchivePath)) is { } root)
            {
                yield return root;
            }
            yield break;
        }
        if (row.Source.FileSystemPath is not { } path || new FileInfo(path).Directory is not { } directory)
        {
            yield break;
        }
        yield return directory.FullName;
        if (Names.Equals(directory.Name, "CD") && directory.Parent is { } parent)
        {
            yield return parent.FullName;
        }
    }

    private static IReadOnlyList<PsxLevelName> Read(string install, CancellationToken token)
    {
        try
        {
            return PsxLevelNameInstall.ReadNames(install, token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

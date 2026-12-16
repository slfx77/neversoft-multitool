// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>The files of a game in its archive.</summary>
/// <param name="archive">The archive. It stays open when this object is disposed.</param>
internal sealed class GameArchive(IArchiveFileSystem archive) : GameFiles
{
    /// <inheritdoc />
    internal override string Name => archive.DisplayPath;

    /// <inheritdoc />
    private protected override bool HasFile(string place) => archive.FindByPath(place) is not null;

    /// <inheritdoc />
    private protected override byte[]? ReadFile(string place) =>
        archive.FindByPath(place) is { } entry ? archive.ReadEntry(entry) : null;

    /// <inheritdoc />
    private protected override IEnumerable<string> FilesBelow(string folder) => archive.Entries
        .Select(static entry => Normalize(entry.FullName))
        .Where(place => place.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    private protected override IArchiveFileSystem? OpenPackage(string stem, string extension) =>
        archive.FindByPath(stem + extension) is { } entry ? archive.TryOpenNested(entry) : null;
}

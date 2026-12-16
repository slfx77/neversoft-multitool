// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>The files of a game in a folder, as they are on its disc or unpacked.</summary>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class GameFolder(string root) : GameFiles
{
    /// <inheritdoc />
    internal override string Name => root;

    /// <inheritdoc />
    private protected override bool HasFile(string place) => FileSystemAssetSource.FindRelativeFile(root, place) is not null;

    /// <inheritdoc />
    private protected override byte[]? ReadFile(string place) =>
        FileSystemAssetSource.FindRelativeFile(root, place) is { } path ? File.ReadAllBytes(path) : null;

    /// <inheritdoc />
    private protected override IEnumerable<string> FilesBelow(string folder) => Find(folder) is { } directory
        ? Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(path => Normalize(Path.GetRelativePath(root, path)))
        : [];

    /// <inheritdoc />
    private protected override IArchiveFileSystem? OpenPackage(string stem, string extension) =>
        Find(stem) is null && FileSystemAssetSource.FindRelativeFile(root, stem + extension) is { } path
            ? ArchiveFileSystem.TryOpen(path)
            : null;

    private string? Find(string folder) =>
        folder.Split('/').Aggregate((string?)root, static (parent, name) => parent is null ? null : Child(parent, name));

    private static string? Child(string parent, string name) => Directory.EnumerateDirectories(parent)
        .FirstOrDefault(child => Path.GetFileName(child).Equals(name, StringComparison.OrdinalIgnoreCase));
}

// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>The files of an unpacked game.</summary>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class GameFolder(string root) : GameFiles
{
    /// <inheritdoc />
    internal override string Name => root;

    /// <inheritdoc />
    public override void Dispose()
    {
        // No file stays open.
    }

    /// <inheritdoc />
    internal override bool Has(string place) => FileSystemAssetSource.FindRelativeFile(root, place) is not null;

    /// <inheritdoc />
    internal override byte[]? Read(string place) =>
        FileSystemAssetSource.FindRelativeFile(root, place) is { } path ? File.ReadAllBytes(path) : null;

    /// <inheritdoc />
    internal override IReadOnlyList<string> Below(string folder, string extension)
    {
        var directory = folder.Split('/').Aggregate((string?)root, static (parent, name) => parent is null ? null : Child(parent, name));
        return directory is null
            ? []
            :
            [
                .. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                    .Where(path => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    .Select(path => Normalize(Path.GetRelativePath(root, path)))
                    .Order(StringComparer.OrdinalIgnoreCase)
            ];
    }

    private static string? Child(string parent, string name) => Directory.EnumerateDirectories(parent)
        .FirstOrDefault(child => Path.GetFileName(child).Equals(name, StringComparison.OrdinalIgnoreCase));
}

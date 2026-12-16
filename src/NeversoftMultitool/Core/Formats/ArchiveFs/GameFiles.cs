// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     The files of a game by their places in it, from an unpacked copy or straight from the game's archive. A copy has the files of
///     a package such as <c>pre/x.pre</c> in the folder <c>pre/x</c>, and here they have the same places in the archive.
/// </summary>
internal abstract class GameFiles : IDisposable
{
    /// <summary>The folder of the copy, or the name of the archive.</summary>
    internal abstract string Name { get; }

    /// <inheritdoc />
    public abstract void Dispose();

    /// <summary>Opens the game that a level belongs to.</summary>
    /// <param name="scene">The level's scene, whose place in the game is <c>levels/x/x.geom.ps2</c>.</param>
    /// <returns>The game's files and the place of the level's folder, or null when the scene is not in such a place.</returns>
    internal static (GameFiles Files, string Folder)? OfLevel(AssetSource scene)
    {
        if (scene is ArchiveAssetSource packed)
        {
            var archive = packed.Backend.FileSystem;
            while (archive.Parent is { } outer)
            {
                archive = outer;
            }

            return FolderOf(packed.Entry.FullName) is { } place ? (new GameArchive(archive), place) : null;
        }

        var folder = Path.GetDirectoryName(scene.FileSystemPath);
        return Path.GetDirectoryName(Path.GetDirectoryName(folder)) is { } root
            ? (new GameFolder(root), Normalize(Path.GetRelativePath(root, folder!)))
            : null;
    }

    /// <summary>Whether the game has a file, without regard to upper and lower case.</summary>
    /// <param name="place">The file's place.</param>
    internal abstract bool Has(string place);

    /// <summary>Reads a file, or returns null when the game has none of that name.</summary>
    /// <param name="place">The file's place.</param>
    internal abstract byte[]? Read(string place);

    /// <summary>The places of all files of a kind in a folder and the folders below it, in alphabetical order.</summary>
    /// <param name="folder">The place of the folder.</param>
    /// <param name="extension">The extension, with its dot.</param>
    internal abstract IReadOnlyList<string> Below(string folder, string extension);

    /// <summary>Writes a place the way that all of them are written here.</summary>
    private protected static string Normalize(string place) => place.Replace('\\', '/').Trim('/');

    private static string? FolderOf(string entry)
    {
        var place = Normalize(entry);
        return place.LastIndexOf('/') is > 0 and var end ? place[..end] : null;
    }
}

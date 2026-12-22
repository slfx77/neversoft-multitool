// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     The files of a game by their places in it, from its folder or straight from its archive. The files of a package such as
///     <c>pre/x.pre</c> have places below <c>pre/x</c>, whether an unpacked copy has that folder or only the package is there.
/// </summary>
internal abstract class GameFiles : IDisposable
{
    private const string PackageFolder = "pre";
    private static readonly string[] PackageExtensions = [".pre", ".prx", ".prg"];

    private readonly Dictionary<string, IReadOnlyList<IArchiveFileSystem>> _packages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The game's folder, or the name of its archive.</summary>
    internal abstract string Name { get; }

    /// <inheritdoc />
    public virtual void Dispose()
    {
        foreach (var package in _packages.Values.SelectMany(static packages => packages))
        {
            package.Dispose();
        }

        _packages.Clear();
        GC.SuppressFinalize(this);
    }

    /// <summary>Opens the game that a level belongs to.</summary>
    /// <param name="scene">The level's scene, whose place in the game is <c>levels/x/x.geom.ps2</c>, or the same in a package.</param>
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

            if (FolderOf(Normalize(packed.Entry.FullName)) is not { } place)
            {
                return null;
            }

            // The Xbox games have their packages on the disc.
            if (PackageRoot(packed.Backend.ArchivePath) is { } disc && IsPackage(packed.Backend.ArchivePath))
            {
                return PackagedGameFiles.Of(new GameFolder(disc),
                    $"{PackageFolder}/{Path.GetFileNameWithoutExtension(packed.Backend.ArchivePath)}/{place}", null);
            }

            var package = packed.Backend.FileSystem.DisplayPath;
            return PackagedGameFiles.Of(new GameArchive(archive), place,
                packed.Backend.FileSystem.Parent is not null && IsPackage(package) ? Path.GetFileNameWithoutExtension(package) : null);
        }

        var folder = Path.GetDirectoryName(scene.FileSystemPath);
        if (Path.GetDirectoryName(Path.GetDirectoryName(folder)) is not { } root)
        {
            return null;
        }

        root = PackageRoot(root) ?? root;
        return PackagedGameFiles.Of(new GameFolder(root), Normalize(Path.GetRelativePath(root, folder!)), null);
    }

    /// <summary>Whether the game has a file, without regard to upper and lower case.</summary>
    /// <param name="place">The file's place.</param>
    internal bool Has(string place) => HasFile(place) || FindInPackage(place) is not null;

    /// <summary>Reads a file, or returns null when the game has none of that name.</summary>
    /// <param name="place">The file's place.</param>
    internal byte[]? Read(string place) =>
        ReadFile(place) ?? (FindInPackage(place) is { } file ? file.Package.ReadEntry(file.Entry) : null);

    /// <summary>The places of all files of a kind in a folder and the folders below it, in alphabetical order.</summary>
    /// <param name="folder">The place of the folder.</param>
    /// <param name="extension">The extension, with its dot.</param>
    internal IReadOnlyList<string> Below(string folder, string extension)
    {
        var places = FilesBelow(folder);
        if (SplitPackage(folder + "/") is var (stem, inside))
        {
            places = places.Concat(Packages(stem).SelectMany(static package => package.Entries)
                .Select(static entry => Normalize(entry.FullName))
                .Where(place => place.StartsWith(inside, StringComparison.OrdinalIgnoreCase)).Select(place => $"{stem}/{place}"));
        }

        return
        [
            .. places.Where(place => place.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>Whether there is a file outside the packages.</summary>
    private protected abstract bool HasFile(string place);

    /// <summary>Reads a file outside the packages, or returns null when there is none.</summary>
    private protected abstract byte[]? ReadFile(string place);

    /// <summary>The places of the files outside the packages in a folder and the folders below it.</summary>
    private protected abstract IEnumerable<string> FilesBelow(string folder);

    /// <summary>Opens a package, or returns null when there is none at a place or its files are in a folder already.</summary>
    /// <param name="stem">The package's place without its extension.</param>
    /// <param name="extension">The extension.</param>
    private protected abstract IArchiveFileSystem? OpenPackage(string stem, string extension);

    /// <summary>Writes a place the way that all of them are written here.</summary>
    private protected static string Normalize(string place) => place.Replace('\\', '/').Trim('/');

    private (IArchiveFileSystem Package, ArchiveEntry Entry)? FindInPackage(string place)
    {
        if (SplitPackage(place) is var (stem, inside))
        {
            foreach (var package in Packages(stem))
            {
                if (package.FindByPath(inside) is { } entry)
                {
                    return (package, entry);
                }
            }
        }

        return null;
    }

    private IReadOnlyList<IArchiveFileSystem> Packages(string stem)
    {
        if (!_packages.TryGetValue(stem, out var packages))
        {
            _packages[stem] = packages =
                [.. PackageExtensions.Select(extension => OpenPackage(stem, extension)).OfType<IArchiveFileSystem>()];
        }

        return packages;
    }

    // pre/x/y is the file y in the package pre/x.pre.
    private static (string Stem, string Inside)? SplitPackage(string place)
    {
        const int start = 4;
        var end = place.StartsWith(PackageFolder + "/", StringComparison.OrdinalIgnoreCase) ? place.IndexOf('/', start) : -1;
        return end < 0 ? null : (place[..end], place[(end + 1)..]);
    }

    // The folder that holds the folder of the packages, when a path is directly in that one.
    private static string? PackageRoot(string path) =>
        Path.GetDirectoryName(path) is { } parent && Path.GetFileName(parent).Equals(PackageFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)
            : null;

    private static bool IsPackage(string path) => PackageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string? FolderOf(string place) => place.LastIndexOf('/') is > 0 and var end ? place[..end] : null;
}

// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>The files of a game in its archive, and those in the packages that the archive holds.</summary>
/// <param name="archive">The archive. It stays open when this object is disposed.</param>
internal sealed class GameArchive(IArchiveFileSystem archive) : GameFiles
{
    private const string PackageFolder = "pre/";
    private static readonly string[] PackageExtensions = [".pre", ".prx"];

    private readonly Dictionary<string, IReadOnlyList<IArchiveFileSystem>> _packages = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    internal override string Name => archive.DisplayPath;

    /// <inheritdoc />
    public override void Dispose()
    {
        foreach (var package in _packages.Values.SelectMany(static packages => packages))
        {
            package.Dispose();
        }

        _packages.Clear();
    }

    /// <inheritdoc />
    internal override bool Has(string place) => Locate(place) is not null;

    /// <inheritdoc />
    internal override byte[]? Read(string place) => Locate(place) is { } file ? file.Owner.ReadEntry(file.Entry) : null;

    /// <inheritdoc />
    internal override IReadOnlyList<string> Below(string folder, string extension) =>
    [
        .. archive.Entries.Select(static entry => Normalize(entry.FullName))
            .Where(place => place.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) &&
                            place.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
    ];

    private (IArchiveFileSystem Owner, ArchiveEntry Entry)? Locate(string place)
    {
        if (archive.FindByPath(place) is { } direct)
        {
            return (archive, direct);
        }

        // pre/x/y is the file y in the package pre/x.pre.
        var end = place.StartsWith(PackageFolder, StringComparison.OrdinalIgnoreCase) ? place.IndexOf('/', PackageFolder.Length) : -1;
        if (end < 0)
        {
            return null;
        }

        foreach (var package in Packages(place[..end]))
        {
            if (package.FindByPath(place[(end + 1)..]) is { } packed)
            {
                return (package, packed);
            }
        }

        return null;
    }

    private IReadOnlyList<IArchiveFileSystem> Packages(string stem)
    {
        if (!_packages.TryGetValue(stem, out var packages))
        {
            _packages[stem] = packages =
            [
                .. PackageExtensions.Select(extension => archive.FindByPath(stem + extension)).OfType<ArchiveEntry>()
                    .Select(archive.TryOpenNested).OfType<IArchiveFileSystem>()
            ];
        }

        return packages;
    }
}

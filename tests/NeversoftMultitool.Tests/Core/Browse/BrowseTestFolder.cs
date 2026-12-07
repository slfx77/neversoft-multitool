// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>A small owned temporary folder opened through a real browser session, as Explore opens sources.</summary>
internal sealed class BrowseTestFolder : IAsyncDisposable
{
    /// <summary>The fixture used by most Files tests: folders, an archive name, PSX models, a bitmap and a text file.</summary>
    internal static readonly (string Path, int Length)[] Standard =
    [
        ("Archives/CD.WAD", 4), ("Psx/Ps1/bits.psx", 5), ("Psx/Ps1/items10.psx", 6), ("Psx/Ps1/items2.psx", 7),
        ("Rle/legal.rle", 8), ("readme.txt", 9)
    ];

    private readonly DirectoryInfo _directory;
    private readonly BrowserSession _session = new();

    /// <summary>Adopts a created folder.</summary>
    /// <param name="directory">The owned folder.</param>
    private BrowseTestFolder(DirectoryInfo directory)
    {
        _directory = directory;
    }

    /// <summary>The folder's full path.</summary>
    internal string Root => _directory.FullName;

    /// <summary>The folder's own name, which Files shows as the root.</summary>
    internal string Name => _directory.Name;

    /// <summary>Writes files whose bytes are 0, 1, 2 ... up to their length.</summary>
    /// <param name="files">Relative '/'-separated paths and lengths.</param>
    /// <returns>The owned folder.</returns>
    internal static BrowseTestFolder Create(params (string Path, int Length)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-files-");
        foreach (var (path, length) in files)
        {
            var full = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, Enumerable.Range(0, length).Select(static value => (byte)value).ToArray());
        }

        return new BrowseTestFolder(directory);
    }

    /// <summary>Writes files with the bytes given, such as archives authored by <see cref="BrowseTestArchives" />.</summary>
    /// <param name="files">Relative '/'-separated paths and bytes.</param>
    /// <returns>The owned folder.</returns>
    internal static BrowseTestFolder CreateFiles(params (string Path, byte[] Data)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-files-");
        foreach (var (path, data) in files)
        {
            var full = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }

        return new BrowseTestFolder(directory);
    }

    /// <summary>The full path of one of the folder's files.</summary>
    /// <param name="relativePath">The file's '/'-separated path in the folder.</param>
    /// <returns>The full path.</returns>
    internal string PathOf(string relativePath) =>
        Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Opens the folder as the session's source.</summary>
    /// <param name="cancellationToken">The test token.</param>
    /// <returns>The current snapshot.</returns>
    internal async Task<BrowserSnapshot> OpenFolderAsync(CancellationToken cancellationToken)
    {
        await _session.ReplaceAsync(new FolderAssetSource(Root), cancellationToken);
        return _session.Current!;
    }

    /// <summary>Opens one of the folder's files as an archive source, as "Open archive" does.</summary>
    /// <param name="relativePath">The file's path in the folder.</param>
    /// <param name="cancellationToken">The test token.</param>
    /// <returns>The current snapshot.</returns>
    internal async Task<BrowserSnapshot> OpenArchiveAsync(string relativePath, CancellationToken cancellationToken)
    {
        await _session.ReplaceAsync(new ExploreArchiveSource(Path.Combine(Root, relativePath)), cancellationToken);
        return _session.Current!;
    }

    /// <summary>Lists the folder as Files does, with the Core name rules alone.</summary>
    /// <param name="cancellationToken">The test token.</param>
    /// <returns>The tree.</returns>
    internal Task<BrowseTree> LoadFolderTreeAsync(CancellationToken cancellationToken) =>
        LoadFolderTreeAsync(new BrowseClassifier(), cancellationToken);

    /// <summary>Lists the folder as Files does.</summary>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">The test token.</param>
    /// <returns>The tree.</returns>
    internal async Task<BrowseTree> LoadFolderTreeAsync(BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        var snapshot = await OpenFolderAsync(cancellationToken);
        return await BrowseTree.LoadFolderAsync(snapshot, classifier, cancellationToken);
    }

    /// <summary>Closes the session, then deletes the folder.</summary>
    /// <returns>Completion after cleanup.</returns>
    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _directory.Delete(recursive: true);
    }
}

// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Connects the original JAMDAT scene members to the static authored view used by the CLI.</summary>
internal sealed class ThawJ2MeLevelCatalog
{
    private static readonly int[] SceneMembers = [25, 27, 29];
    private readonly Lock _gate = new();
    private IArchiveFileSystem? _activeArchive;
    private ThawGraphBundleFile? _activeBundle;

    internal static bool ContainsScenes(string jarPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(jarPath);
            return archive is { Type: ArchiveAssetType.Jar } jar && jar.Entries.Any(entry =>
                JamdatArchive.IsFirstChunk(entry.Name) && FindLoader(jar, entry) is not null);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return false;
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend jar, ArchiveEntry primary,
        IArchiveFileSystem bundle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (jar.Type != ArchiveAssetType.Jar || bundle.Type != ArchiveAssetType.Jamdat ||
            !ReferenceEquals(bundle.Parent, jar.FileSystem) || bundle.DisplayPath != $"{jar.DisplayPath}::{primary.FullName}" ||
            !JamdatArchive.IsFirstChunk(primary.Name) || FindLoader(jar.FileSystem, primary) is not { } loader)
        {
            return [];
        }

        try
        {
            var bytes = jar.ReadEntryBytes(loader);
            return Rows(new ArchiveAssetSource(jar, primary), bundle, bytes, [jar.ArchivePath]);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return [];
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadLoose(string path, IArchiveFileSystem bundle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bundle.Type != ArchiveAssetType.Jamdat || bundle.Parent is not null || !JamdatArchive.IsFirstChunk(path))
        {
            return [];
        }

        try
        {
            var loaderPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "i.class");
            using var loader = File.OpenRead(loaderPath);
            if (loader.Length is < 1 or > 1024 * 1024)
            {
                return [];
            }

            var bytes = new byte[(int)loader.Length];
            loader.ReadExactly(bytes);
            var primary = new FileSystemAssetSource(path);
            using var first = primary.OpenRead(token);
            var inputs = JamdatArchive.GetChunkPaths(first, path).Append(loaderPath).ToArray();
            token.ThrowIfCancellationRequested();
            return Rows(primary, bundle, bytes, inputs);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return [];
        }
    }

    private HandsetLevel2DSource[] Rows(AssetSource source, IArchiveFileSystem bundle, byte[] loader,
        IReadOnlyList<string> protectedPaths)
    {
        if (ThawGraphBundleFile.IdentifyLoader(loader).MemberCount != bundle.Entries.Count)
        {
            return [];
        }

        return SceneMembers.Select((member, index) => new HandsetLevel2DSource("American Wasteland J2ME Level",
            FormattableString.Invariant($"Level {index + 1}"), source, protectedPaths,
            token => Render(bundle, loader, member, token),
            memberSelection: FormattableString.Invariant($"member_{member:D3}"))).ToArray();
    }

    private Level2DRender Render(IArchiveFileSystem archive, byte[] loader, int member, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_activeArchive, archive) || _activeBundle is null)
            {
                _activeBundle = ThawGraphBundleFile.Parse(archive, loader, token);
                _activeArchive = archive;
            }

            var view = ThawSceneRenderer.Render(_activeBundle, member, token);
            return new Level2DRender(view.Viewport.Width, view.Viewport.Height, view.Pixels);
        }
    }

    private static ArchiveEntry? FindLoader(IArchiveFileSystem jar, ArchiveEntry primary)
    {
        var loaders = jar.Entries.Where(entry => entry.Directory == primary.Directory &&
            entry.Name.Equals("i.class", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return loaders is [{ Name: "i.class", Size: > 0 and <= 1024 * 1024 } loader] ? loader : null;
    }

    private static bool IsInvalidSource(Exception error) =>
        (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);
}

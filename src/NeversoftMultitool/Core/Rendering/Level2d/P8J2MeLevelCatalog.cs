// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Indexes handset levels during one Explore scan and shares one decoded package across its five rows.</summary>
internal sealed class P8J2MeLevelCatalog
{
    private readonly Lock _renderGate = new();
    private P8ScenePackage? _selectedPackage;
    private P8SceneFile? _selectedScene;

    internal IReadOnlyList<HandsetLevel2DSource> ReadFolder(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var canvas = FileSystemAssetSource.FindRelativeFile(root, "a.class") ??
                         FileSystemAssetSource.FindRelativeFile(root, "Contents/a.class");
            if (canvas is null || Path.GetFileName(canvas) != "a.class") return [];
            var files = Directory.GetFiles(Path.GetDirectoryName(canvas)!);
            var bundles = files.Where(file => P8ScenePackage.IsBundle(Path.GetFileName(file))).ToArray();
            if (bundles.Any(file => File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))) return [];
            var package = P8ScenePackage.Read(new FileSystemAssetSource(canvas),
                bundles.Select(file => new FileSystemAssetSource(file)), token);
            return Rows(package, files);
        }
        catch (Exception error) when (Unrecognized(error))
        {
            return [];
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Jar || archive.FindByPath("a.class") is null) return [];
        try
        {
            return Rows(P8ScenePackage.Read(archive, token), [archive.ArchivePath]);
        }
        catch (Exception error) when (Unrecognized(error))
        {
            return [];
        }
    }

    private static bool Unrecognized(Exception error) =>
        (error is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException
            or OverflowException) && ArchiveFileSystem.IsUnmarkedInputFailure(error);

    private HandsetLevel2DSource[] Rows(P8ScenePackage package, IReadOnlyList<string> protectedPaths)
    {
        return Enumerable.Range(0, 5).Select(index =>
        {
            var key = FormattableString.Invariant($"level_{index:D2}");
            return new HandsetLevel2DSource("Project 8 J2ME Level", key, package.LevelBundle(index), protectedPaths,
                token => Render(package, index, token), memberSelection: key);
        }).ToArray();
    }

    private Level2DRender Render(P8ScenePackage package, int index, CancellationToken token)
    {
        lock (_renderGate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(package, _selectedPackage) || _selectedScene is null)
            {
                _selectedScene = P8SceneFile.Read(package, token);
                _selectedPackage = package;
            }
            var level = _selectedScene.Levels[index];
            var view = P8SceneRenderer.Overview(P8SceneRenderer.GetBounds(_selectedScene, level));
            var art = P8SceneRenderer.Render(_selectedScene, level, view).Composite;
            token.ThrowIfCancellationRequested();
            return new Level2DRender(view.Width, view.Height, art);
        }
    }
}

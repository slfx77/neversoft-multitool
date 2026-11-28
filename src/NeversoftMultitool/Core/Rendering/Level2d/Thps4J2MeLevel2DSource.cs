// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>One verified handset scene, including the original rider at the game's reset position.</summary>
internal sealed class Thps4J2MeLevel2DSource : ILevel2DSource
{
    private readonly Thps4J2MeSceneFile _scene;
    private readonly int _index;
    private readonly IReadOnlyList<string> _protectedPaths;

    private Thps4J2MeLevel2DSource(Thps4J2MeSceneFile scene, int index, AssetSource background,
        IReadOnlyList<string> protectedPaths)
    {
        _scene = scene;
        _index = index;
        Background = background;
        _protectedPaths = protectedPaths;
    }

    internal AssetSource Background { get; }
    public string DisplayName => Thps4J2MeSceneFile.BackgroundNames[_index];
    public IReadOnlyList<Level2DLayer> Layers { get; } = [Level2DLayer.Art];

    public Level2DRender? Render(Level2DLayer layer) => layer == Level2DLayer.Art ? RenderArt(default) : null;

    private Level2DRender RenderArt(CancellationToken token) =>
        new(Thps4J2MeSceneFile.Width, Thps4J2MeSceneFile.Height, _scene.Render(_index, token: token).Composite);

    internal DecodedImage MakeThumbnail(int pixels, CancellationToken token)
    {
        var art = RenderArt(token);
        return ImageThumbnailFitter.Fit(new DecodedImage(art.Width, art.Height, art.Rgba), pixels, token);
    }

    internal (int Width, int Height) ExportPng(string target, Level2DLayer layer, CancellationToken token)
    {
        if (layer != Level2DLayer.Art)
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
        TransactionalOutputFile.WriteTransactionally(target, _protectedPaths, stage =>
        {
            var art = RenderArt(token);
            ImageWriter.WritePng(stage, art.Width, art.Height, art.Rgba);
        }, token);
        return (Thps4J2MeSceneFile.Width, Thps4J2MeSceneFile.Height);
    }

    internal static IReadOnlyList<Thps4J2MeLevel2DSource> ReadFolder(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = File.Exists(Path.Combine(path, "THPS4.class")) ? path : Path.Combine(path, "Contents");
        if (!File.Exists(Path.Combine(directory, "THPS4.class")))
        {
            return [];
        }
        var paths = Directory.GetFiles(directory);
        return Read(paths.Select(file => new FileSystemAssetSource(file)), paths, token);
    }

    internal static IReadOnlyList<Thps4J2MeLevel2DSource> ReadArchive(ArchiveAssetBackend archive,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Jar || archive.FindByPath("THPS4.class") is null)
        {
            return [];
        }
        return Read(archive.Entries.Where(entry => entry.FullName == entry.Name)
            .Select(entry => new ArchiveAssetSource(archive, entry)), [archive.ArchivePath], token);
    }

    private static IReadOnlyList<Thps4J2MeLevel2DSource> Read(IEnumerable<AssetSource> members,
        IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        var resources = new Dictionary<string, AssetSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            if (!resources.TryAdd(member.EntryName, member))
            {
                return [];
            }
        }
        try
        {
            var scene = Thps4J2MeSceneFile.Read(resources, token);
            return Thps4J2MeSceneFile.BackgroundNames.Select((name, index) =>
                new Thps4J2MeLevel2DSource(scene, index, resources[name + ".png"], protectedPaths)).ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // Incomplete extractions and other handset revisions do not own these scene definitions.
            return [];
        }
    }
}

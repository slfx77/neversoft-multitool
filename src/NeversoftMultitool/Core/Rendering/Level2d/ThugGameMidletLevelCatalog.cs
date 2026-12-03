// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Opens the seven Underground GameMIDlet levels at their authored reset state.</summary>
internal static class ThugGameMidletLevelCatalog
{
    internal const string EntryPoint = "jamdat/GameMIDlet.class";
    private const string BoxName = "s.box";
    private const string SequenceName = "s.seq";
    private const int LevelCount = 7;

    internal static IReadOnlyList<HandsetLevel2DSource> ReadFolder(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = File.Exists(Path.Combine(path, EntryPoint)) ? path : Path.Combine(path, "Contents");
        var marker = Path.Combine(directory, EntryPoint);
        if (!File.Exists(marker))
        {
            return [];
        }

        return Read(Find, [marker, .. Directory.GetFiles(directory)], token);

        AssetSource? Find(string name)
        {
            var file = Path.Combine(directory, name);
            return File.Exists(file) ? new FileSystemAssetSource(file) : null;
        }
    }

    internal static IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return archive.Type == ArchiveAssetType.Jar
            ? Read(name => HandsetLevelResources.Find(archive, name), [archive.ArchivePath], token)
            : [];
    }

    private static IReadOnlyList<HandsetLevel2DSource> Read(Func<string, AssetSource?> find,
        IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        try
        {
            var marker = find(EntryPoint);
            var boxMember = find(BoxName);
            var seqMember = find(SequenceName);
            if (marker is null || boxMember is null || seqMember is null)
            {
                return [];
            }

            var entryPoint = HandsetLevelResources.Read(marker, 64 * 1024, token);
            if (entryPoint.Length < sizeof(uint) || BinaryPrimitives.ReadUInt32BigEndian(entryPoint) != 0xcafebabe)
            {
                return [];
            }

            var box = HandsetLevelResources.Read(boxMember, 321, token);
            if (box.Length != 321)
            {
                return [];
            }
            var sequence = HandsetLevelResources.Read(seqMember, 64 * 1024, token);
            var levels = new HandsetLevel2DSource[LevelCount];
            for (var index = 0; index < levels.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var name = FormattableString.Invariant($"l{index}");
                if (find(name + ".bin") is not { } member)
                {
                    return [];
                }

                var scene = ThugGameMidletSceneFile.Parse(HandsetLevelResources.Read(member, 64 * 1024, token));
                var sprites = ThugGameMidletSpriteFile.Parse(box, sequence, scene.ResourceFile);
                var view = ThugGameMidletSceneRenderer.Render(scene, sprites, index);
                var art = new Level2DRender(view.Width, view.Height, view.Pixels);
                levels[index] = new HandsetLevel2DSource("THUG J2ME Level", name, member, protectedPaths, cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    return art;
                });
            }
            return levels;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException
                                   or UnauthorizedAccessException or OverflowException)
        {
            return [];
        }
    }
}

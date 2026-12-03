// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Levels from the original Underground and Underground Level Pack Screen engines.</summary>
internal static class ThugScreenLevelCatalog
{
    private const string ScreenClass = "Screen.class";
    private const string MapFile = "levels.lvl";
    private const int MaximumResourceBytes = 1024 * 1024;
    private static readonly string[] Packages = ["THUG", "THUG_LevelPack"];

    internal static bool HasArchiveScreen(IReadOnlySet<string> names) =>
        Packages.Any(package => names.Contains($"{package}/{ScreenClass}") && names.Contains($"{package}/{MapFile}"));

    internal static IReadOnlyList<HandsetLevel2DSource> ReadFolder(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(Path.Combine(path, ScreenClass)))
        {
            return ReadFolderPackage(path, token);
        }

        var contents = Path.Combine(path, "Contents");
        return Packages.SelectMany(package => ReadFolderPackage(Path.Combine(path, package), token)
            .Concat(ReadFolderPackage(Path.Combine(contents, package), token))).ToArray();
    }

    internal static IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend archive,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return archive.Type == ArchiveAssetType.Jar
            ? Packages.SelectMany(package => Read(name => HandsetLevelResources.Find(archive, $"{package}/{name}"),
                [archive.ArchivePath], token)).ToArray()
            : [];
    }

    private static IReadOnlyList<HandsetLevel2DSource> ReadFolderPackage(string path, CancellationToken token)
    {
        if (!File.Exists(Path.Combine(path, ScreenClass)))
        {
            return [];
        }
        return Read(Find, Directory.GetFiles(path), token);

        FileSystemAssetSource? Find(string name)
        {
            var file = Path.Combine(path, name);
            return File.Exists(file) ? new FileSystemAssetSource(file) : null;
        }
    }

    private static IReadOnlyList<HandsetLevel2DSource> Read(Func<string, AssetSource?> find,
        IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (find(ScreenClass) is not { } marker || find(MapFile) is not { } maps)
            {
                return [];
            }
            var screen = HandsetLevelResources.Read(marker, MaximumResourceBytes, token);
            if (screen.Length < sizeof(uint) || BinaryPrimitives.ReadUInt32BigEndian(screen) != 0xcafebabe)
            {
                return [];
            }

            var file = ThugLevelFile.Read(() => HandsetLevelResources.Read(maps, MaximumResourceBytes, token),
                name => find(name) is { } companion
                    ? HandsetLevelResources.Read(companion, MaximumResourceBytes, token)
                    : null);
            var format = file.IsLevelPack ? "THUG Level Pack J2ME Level" : "THUG J2ME Level";
            return file.Levels.Select(level =>
            {
                token.ThrowIfCancellationRequested();
                ThugLevelRenderer.ResolveObjects(file, level);
                var key = FormattableString.Invariant($"level_{level.Index:D2}");
                var view = new ThugSceneView(0, 0, level.PixelWidth, level.PixelHeight);
                return new HandsetLevel2DSource(format, key, maps, protectedPaths, cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    var art = ThugLevelRenderer.Render(file, level, view).Composite;
                    cancellation.ThrowIfCancellationRequested();
                    return new Level2DRender(view.Width, view.Height, art);
                }, memberSelection: key);
            }).ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException
                                   or UnauthorizedAccessException or OverflowException)
        {
            return [];
        }
    }
}

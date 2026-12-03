// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Discovers handset scene packages before keeping their archive inputs alive for Levels.</summary>
internal static class HandsetLevelArchiveCatalog
{
    internal static bool HasSceneInputs(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var entries = JarArchive.GetFileList(path);
            token.ThrowIfCancellationRequested();
            var names = entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
            return names.Contains(Thps4J2MeLevel2DSource.EntryPoint) ||
                   names.Contains(ThugGameMidletLevelCatalog.EntryPoint) ||
                   ThugScreenLevelCatalog.HasArchiveScreen(names) ||
                   (names.Contains("a.class") && entries.Any(entry => P8ScenePackage.IsBundle(entry.Name)));
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or NotSupportedException) &&
                                     ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return false;
        }
    }

    internal static IEnumerable<HandsetLevel2DSource> ReadEarlyLevels(ArchiveAssetBackend archive,
        CancellationToken token) =>
        Thps4J2MeLevel2DSource.ReadArchive(archive, token)
            .Concat(ThugGameMidletLevelCatalog.ReadArchive(archive, token))
            .Concat(ThugScreenLevelCatalog.ReadArchive(archive, token));
}

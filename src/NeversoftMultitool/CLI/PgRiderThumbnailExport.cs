// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal static class PgRiderThumbnailExport
{
    internal static PgRiderPoseSource? TryOpen(string input, CancellationToken token)
    {
        if (Directory.Exists(input))
        {
            var files = Directory.EnumerateFiles(input, "*.jar", new EnumerationOptions
                { MatchCasing = MatchCasing.CaseInsensitive });
            return OpenOnlyOriginal(files.Select(path => new FileSystemAssetSource(path)), token);
        }
        if (input.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return OpenOnlyOriginal([new FileSystemAssetSource(input)], token);
        }
        if (!input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            ArchiveAssetBackend.TryOpenIncludingZip(input) is not { } archive)
        {
            return null;
        }
        using (archive.FileSystem)
        {
            return OpenOnlyOriginal(archive.Entries.Where(entry => entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                .Select(entry => new ArchiveAssetSource(archive, entry)), token);
        }
    }

    private static PgRiderPoseSource? OpenOnlyOriginal(IEnumerable<AssetSource> sources, CancellationToken token)
    {
        (AssetSource Source, string Identity)? selected = null;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var identity = ReadIdentity(source, token);
            if (identity is null)
            {
                continue;
            }
            if (selected is not null)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.ActorThumbnails.AmbiguousPgPackage"));
            }
            selected = (source, identity);
        }
        return selected is { } package ? PgRiderPoseSource.Open(package.Source, package.Identity, token) : null;
    }

    private static string? ReadIdentity(AssetSource source, CancellationToken token)
    {
        try
        {
            return PgSceneSource.ReadOriginalAreaIndex(source, token)?.PackageHash;
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) &&
                                       ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return null;
        }
    }
}

// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Opens one original American Wasteland handset rider for offline export.</summary>
internal static class ThawRiderThumbnailSource
{
    private const string PrimaryChunk = "game.0";

    internal static IJ2meRiderPoseSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(input))
        {
            return input.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                ? TryOpenJar(input, token)
                : TryOpenExtracted(input, token);
        }

        var jars = Directory.EnumerateFiles(input, "*.jar", new EnumerationOptions
            { MatchCasing = MatchCasing.CaseInsensitive });
        var packaged = SelectSingle(jars.Select(path => TryOpenJar(path, token)));
        if (packaged is not null)
        {
            return packaged;
        }

        return SelectSingle([
            TryOpenExtracted(Path.Combine(input, PrimaryChunk), token),
            TryOpenExtracted(Path.Combine(input, "Contents", PrimaryChunk), token)
        ]);
    }

    internal static IJ2meRiderPoseSource? TryOpenJar(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar is not { Type: ArchiveAssetType.Jar } || ArchiveAssetBackend.TryBorrowLegacy(jar) is not { } backend ||
            backend.FindAllByName(PrimaryChunk).Take(2).ToArray() is not [var primary])
        {
            return null;
        }

        using var bundle = jar.TryOpenNested(primary, token);
        // Materialize the rider while both archive cursors still own the original members.
        return bundle is null ? null : ThawRiderPoseSource.TryBind(new ArchiveAssetSource(backend, primary), bundle, token)?.Invoke(token);
    }

    private static IJ2meRiderPoseSource? TryOpenExtracted(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.GetFileName(path).Equals(PrimaryChunk, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return null;
        }

        using var bundle = ArchiveFileSystem.TryOpen(path);
        return bundle is null ? null : ThawRiderPoseSource.TryBind(new FileSystemAssetSource(path), bundle, token)?.Invoke(token);
    }

    private static IJ2meRiderPoseSource? SelectSingle(IEnumerable<IJ2meRiderPoseSource?> candidates)
    {
        IJ2meRiderPoseSource? selected = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null)
            {
                continue;
            }

            if (selected is not null)
            {
                throw new InvalidDataException("More than one original American Wasteland J2ME source was found. Select a single JAR or extracted game.0 file.");
            }

            selected = candidate;
        }

        return selected;
    }
}

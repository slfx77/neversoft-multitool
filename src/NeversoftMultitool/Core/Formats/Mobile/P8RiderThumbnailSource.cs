// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>The original Project 8 handset gameplay rider at the default selected pose.</summary>
internal static class P8RiderThumbnailSource
{
    internal static (DecodedImage Image, string ProtectedPath)? TryRender(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(input))
        {
            var jars = Directory.EnumerateFiles(input, "*.jar", new EnumerationOptions
                { MatchCasing = MatchCasing.CaseInsensitive });
            return RenderSinglePackage(jars.Select(path => new FileSystemAssetSource(path)), token);
        }

        if (input.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return RenderSinglePackage([new FileSystemAssetSource(input)], token);
        }

        if (!input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            ArchiveAssetBackend.TryOpenIncludingZip(input) is not { } archive)
        {
            return null;
        }

        using (archive.FileSystem)
        {
            var jars = archive.Entries.Where(entry => entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            return RenderSinglePackage(jars.Select(entry => new ArchiveAssetSource(archive, entry)), token);
        }
    }

    private static (DecodedImage Image, string ProtectedPath)? RenderSinglePackage(IEnumerable<AssetSource> packages,
        CancellationToken token)
    {
        P8RiderPoseSource? selected = null;
        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            if (P8RiderPoseSource.TryOpen(package, token) is not { } rider)
            {
                continue;
            }

            if (selected is not null)
            {
                throw new InvalidDataException("More than one original Project 8 J2ME package was found. Select a single JAR.");
            }

            selected = rider;
        }

        return selected is null ? null : (selected.RenderDefault(token), selected.ProtectedPath);
    }
}

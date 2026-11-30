// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Finds a single original Project 8 handset rider for thumbnail export.</summary>
internal static class P8RiderThumbnailSource
{
    internal static P8RiderPoseSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(input))
        {
            var jars = Directory.EnumerateFiles(input, "*.jar", new EnumerationOptions
                { MatchCasing = MatchCasing.CaseInsensitive });
            var jar = OpenSingle(jars.Select(path => new FileSystemAssetSource(path)), token);
            if (jar is not null)
            {
                return jar;
            }

            string[] canvases = [Path.Combine(input, "a.class"), Path.Combine(input, "Contents", "a.class")];
            return OpenSingle(canvases.Where(File.Exists).Select(path => new FileSystemAssetSource(path)), token);
        }

        if (input.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(input) == "a.class")
        {
            return P8RiderPoseSource.TryOpen(new FileSystemAssetSource(input), token);
        }

        if (!input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            ArchiveAssetBackend.TryOpenIncludingZip(input) is not { } archive)
        {
            return null;
        }

        using (archive.FileSystem)
        {
            var jars = archive.Entries.Where(entry => entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            return OpenSingle(jars.Select(entry => new ArchiveAssetSource(archive, entry)), token);
        }
    }

    private static P8RiderPoseSource? OpenSingle(IEnumerable<AssetSource> sources, CancellationToken token)
    {
        P8RiderPoseSource? selected = null;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (P8RiderPoseSource.TryOpen(source, token) is not { } rider)
            {
                continue;
            }

            if (selected is not null)
            {
                throw new InvalidDataException("More than one original Project 8 J2ME source was found. Select a single JAR or extracted a.class file.");
            }

            selected = rider;
        }

        return selected;
    }
}

// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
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
            return TryRender(new FileSystemAssetSource(input), token);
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

    // The caller keeps an archive-backed source alive until the pixels have been read.
    internal static (DecodedImage Image, string ProtectedPath)? TryRender(AssetSource package, CancellationToken token)
        => RenderSinglePackage([package], token);

    private static (DecodedImage Image, string ProtectedPath)? RenderSinglePackage(IEnumerable<AssetSource> packages,
        CancellationToken token)
    {
        (P8PoseAssemblyFile File, string Path)? selected = null;
        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            using var jar = package switch
            {
                ArchiveAssetSource member => member.Backend.FileSystem.TryOpenNested(member.Entry, token),
                { FileSystemPath: { } path } => ArchiveFileSystem.TryOpen(path),
                _ => null
            };
            if (jar is null || P8PoseAssemblyFile.TryRead(jar, token) is not { } file)
            {
                continue;
            }

            if (selected.HasValue)
            {
                throw new InvalidDataException("More than one original Project 8 J2ME package was found. Select a single JAR.");
            }

            selected = (file, Path.GetFullPath(jar.ContainerPath));
        }

        if (selected is not { } original)
        {
            return null;
        }

        var plan = P8PoseAssemblyRenderer.Plan(original.File, new P8PoseRenderRequest(3), token);
        var image = new DecodedImage(plan.View.Width, plan.View.Height, P8PoseAssemblyRenderer.Render(plan, token));
        return (image, original.Path);
    }
}

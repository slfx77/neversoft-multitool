using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture;
using SixLabors.ImageSharp;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source-safe Texture PNG export; existing bitmap-only CLI/output stays separate.</summary>
public static class GbcTextureOutput
{
    public const int MaximumPngBytes = 32 * 1024 * 1024;

    public static string GetOutputDirectory(string outputRoot, string relativePath, bool createSubdirectories,
        GbcTextureCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var sourceDirectory =
            Path.ChangeExtension(StandardImagePaths.GetOutputPath(outputRoot, relativePath, createSubdirectories),
                null) + "-images";
        return ArchiveExtractionPath.GetContainedPath(sourceDirectory, catalog.TitleId, "GBC title images");
    }

    public static int WritePngs(GbcTextureCatalog catalog, string directory, IEnumerable<string?> protectedSources,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(catalog);
        var sources = TransactionalOutputFile.PrepareSources(protectedSources, token);
        var paths = catalog.Entries.Select(entry =>
            ArchiveExtractionPath.GetContainedPath(directory, entry.RelativePngPath, "GBC images")).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
        {
            throw new InvalidDataException("Duplicate GBC image output");
        }

        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            for (var parent = Path.GetDirectoryName(Path.GetFullPath(path));
                 parent != null;
                 parent = Path.GetDirectoryName(parent))
            {
                if (File.Exists(parent))
                {
                    throw new InvalidDataException("GBC image output parent is a file");
                }
            }

            if (Directory.Exists(path))
            {
                throw new InvalidDataException("GBC image output file is a directory");
            }

            sources.RejectAliases(path);
        }

        var encoded = new byte[paths.Length][];
        long total = 0;
        for (var index = 0; index < paths.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            using var image = catalog.Render(index, token);
            using var stream = new MemoryStream();
            PngExporter.WriteImage(image, stream, CancellationToken.None);
            total += stream.Length;
            if (total > MaximumPngBytes)
            {
                throw new InvalidDataException("GBC image PNG batch exceeds 32 MiB");
            }

            encoded[index] = stream.ToArray();
        }

        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            sources.RejectAliases(path);
        }

        for (var index = 0; index < paths.Length; index++)
        {
            var bytes = encoded[index];
            TransactionalOutputFile.WriteTransactionally(paths[index], sources,
                temporary => File.WriteAllBytes(temporary, bytes), token);
        }

        return paths.Length;
    }
}

using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture;
using SixLabors.ImageSharp;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>PNG-only Texture-tab export of source-proven GBC bitmap owners.</summary>
public static class GbcBitmapTextureOutput
{
    public static string GetOutputDirectory(string outputRoot, string relativePath, bool createSubdirectories)
    {
        var imagePath = StandardImagePaths.GetOutputPath(outputRoot, relativePath, createSubdirectories);
        return Path.ChangeExtension(imagePath, null) + "-bitmaps";
    }

    /// <summary>Validate every destination and materialize all PNGs before publishing the first.</summary>
    public static int WritePngs(GbcBitmapCatalog catalog, string directory,
        IEnumerable<string?> protectedSources, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(catalog);
        var sources = TransactionalOutputFile.PrepareSources(protectedSources, token);
        var paths = catalog.Entries.Select(bitmap => Path.Combine(directory, bitmap.Name + ".png")).ToArray();
        foreach (var path in paths)
        {
            for (var parent = Path.GetDirectoryName(Path.GetFullPath(path));
                 parent != null;
                 parent = Path.GetDirectoryName(parent))
            {
                if (File.Exists(parent))
                {
                    throw new InvalidDataException("GBC bitmap output parent is a file");
                }
            }

            if (Directory.Exists(path))
            {
                throw new InvalidDataException("GBC bitmap output file is a directory");
            }

            sources.RejectAliases(path);
        }

        var encoded = new byte[paths.Length][];
        long totalBytes = 0;
        for (var index = 0; index < paths.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            using var image = catalog.Render(index, token);
            using var stream = new MemoryStream();
            PngExporter.WriteImage(image, stream, CancellationToken.None);
            totalBytes += stream.Length;
            if (totalBytes > 4 * 1024 * 1024)
            {
                throw new InvalidDataException("GBC bitmap PNG output exceeds its bound");
            }

            encoded[index] = stream.ToArray();
        }

        foreach (var path in paths)
        {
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

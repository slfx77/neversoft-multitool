using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Preserves folders and nested container names when exporting standard images.</summary>
public static class StandardImagePaths
{
    public static string GetOutputPath(string outputRoot, string relativePath, bool createSubdirectories = true)
    {
        var parts = relativePath.Replace('\\', '/').Split("::");
        if (parts.Length > 1)
        {
            parts[0] = Path.GetFileName(parts[0]);
        }

        var path = string.Join('/', parts);
        if (!createSubdirectories)
        {
            path = Path.GetFileName(path);
        }
        // Keep the source suffix to distinguish same-stem PNG and BMP resources.
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            path += ".png";
        }

        return ArchiveExtractionPath.GetContainedPath(outputRoot, path, "Image output");
    }
}

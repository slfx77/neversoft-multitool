namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Finds Blender support files shipped with the app or its single-file launcher.</summary>
internal static class BlenderAppFiles
{
    internal static string? Find(params string[] relativePaths) =>
        Find(AppContext.BaseDirectory, Environment.ProcessPath, relativePaths);

    internal static string? Find(string appBase, string? processPath, string[] relativePaths)
    {
        var file = FindIn(appBase);
        if (file is not null || processPath is null ||
            string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return file;
        }

        // WinUI's single-file extraction can set AppContext.BaseDirectory to the cache.
        var installDirectory = Path.GetDirectoryName(processPath);
        return string.IsNullOrEmpty(installDirectory) ? null : FindIn(installDirectory);

        string? FindIn(string directory) =>
            relativePaths.Select(path => Path.Combine(directory, path)).FirstOrDefault(File.Exists);
    }
}

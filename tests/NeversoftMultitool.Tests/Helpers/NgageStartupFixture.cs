using System.Text.Json;
using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Helpers;

internal static class NgageStartupFixture
{
    internal static string PathToArchive(TestPaths paths)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().FirstOrDefault(item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("platform").GetString() == "N-Gage");
        Assert.SkipWhen(variant.ValueKind == JsonValueKind.Undefined, "Imported N-Gage corpus unavailable.");
        var directory = Path.Combine(root!, variant.GetProperty("outputPath").GetString()!);
        return Directory.GetFiles(directory, "game_data.dz", SearchOption.AllDirectories).Single();
    }

    internal static ArchiveAssetBackend Open(TestPaths paths)
    {
        return Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(PathToArchive(paths)));
    }

    internal static ArchiveAssetSource Source(ArchiveAssetBackend archive, string name)
    {
        return new ArchiveAssetSource(archive,
            archive.FindEntry(name) ?? throw new InvalidDataException("Absent N-Gage corpus member"));
    }
}
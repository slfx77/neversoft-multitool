// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Named scene definitions and default loading artwork in the THPS4 Windows installation.</summary>
internal static class Thps4PcParkCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const string Executable = "Skate4.exe";
    private const string Manifest = "Levels.qb";

    internal sealed record Park(string Name, string LevelStem, string ScenePath, string? SkyScenePath,
        string? OuterShellScenePath, string? ArtworkPath);

    /// <summary>Accepts the game folder, its install parent or data folder, the executable, or the exact manifest.</summary>
    internal static string? FindManifest(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (File.Exists(path))
        {
            var parent = Path.GetDirectoryName(path)!;
            if (Names.Equals(Path.GetFileName(path), Executable)) return FromGame(parent);
            if (!Names.Equals(Path.GetFileName(path), Manifest)) return null;
            var game = Directory.GetParent(parent)?.Parent;
            var manifest = game is null ? null : FromGame(game.FullName);
            return Names.Equals(path, manifest) ? manifest : null;
        }
        if (!Directory.Exists(path)) return null;
        if (Names.Equals(Path.GetFileName(path), "data") && Directory.GetParent(path) is { } owner)
            return FromGame(owner.FullName);
        var direct = FromGame(path);
        var nestedExecutable = FileSystemAssetSource.FindRelativeFile(path, "Game/" + Executable);
        var nested = nestedExecutable is null ? null : FromGame(Path.GetDirectoryName(nestedExecutable)!);
        return direct != null && nested != null ? null : direct ?? nested;
    }

    private static string? FromGame(string game) =>
        FileSystemAssetSource.FindRelativeFile(game, Executable) is null ? null :
            FileSystemAssetSource.FindRelativeFile(game, "data/scripts/" + Manifest);

    /// <summary>Returns complete named scene owners in file order. Artwork is optional. A display title can repeat.</summary>
    internal static IReadOnlyList<Park> Read(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var manifest = FindManifest(input);
            if (manifest is null) return [];
            using var stream = File.OpenRead(manifest);
            var qb = QbFile.Parse(stream, Manifest, token);
            if (!Thps4PcLevelManifest.TryParse(qb, out var entries)) return [];
            var data = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
            string? FindScene(string name) => FileSystemAssetSource.FindRelativeFile(data,
                $"levels/{name}/{name}{Thps4PcDatSceneFile.SceneSuffix}");
            var parks = new List<Park>();
            foreach (var entry in entries.Values)
            {
                token.ThrowIfCancellationRequested();
                if (entry.DisplayName is not { } title ||
                    Thps4PcLevelManifest.ResolveEntry(entry, manifest, FindScene) is not { } owner) continue;
                var art = entry.LoadingScreen is { } image
                    ? FileSystemAssetSource.FindRelativeFile(data, $"images/{image}img.dat") : null;
                parks.Add(new Park(title, entry.LevelName, owner.LevelScenePath, owner.SkyScenePath,
                    owner.OuterShellScenePath, art));
            }
            return parks;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or OverflowException)
        {
            return [];
        }
    }
}

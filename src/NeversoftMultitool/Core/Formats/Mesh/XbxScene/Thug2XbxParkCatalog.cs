// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Menu identity and original optional loading artwork shared by loose and packed THUG2 parks.</summary>
internal interface IThug2XbxPark
{
    string Name { get; }
    string LevelStem { get; }
    string? ArtworkPath { get; }
    bool IsNetworkVariant { get; }
    int MenuIndex { get; }
}

/// <summary>Named THUG2 parks from direct Windows files or the Xbox and Windows extracted PRE layouts.</summary>
internal static class Thug2XbxParkCatalog
{
    private const string Levels = "scripts/game/Levels.qb";
    private const string Menu = "scripts/game/menu/gamemenu_levelselect.qb";
    private const string Extracted = "pre/qb_scripts/";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal;

    internal sealed record Park(string Name, string LevelStem, string ScenePath, string SkyScenePath,
        string? ArtworkPath, bool IsNetworkVariant, int MenuIndex) : IThug2XbxPark;

    /// <summary>Finds the preferred shipping manifest for a folder, or the exact generation for a selected file.</summary>
    internal static string? FindManifest(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            if (File.Exists(path))
            {
                var file = new FileInfo(path);
                if (Names.Equals(file.Name, "default.xbe") && file.Directory is { } owner)
                {
                    return FindIn(owner.FullName, "data/" + Extracted);
                }
                if (file.Name.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase))
                {
                    return Thug2XbxLevelManifest.FindSceneManifest(path);
                }
                if (ManifestOwner(path) is not { } manifest)
                {
                    return null;
                }
                var selected = FindIn(manifest.DataDirectory, manifest.IsExtracted ? Extracted : "");
                return selected != null && Paths.Equals(path, selected) ? selected : null;
            }
            if (!Directory.Exists(path))
            {
                return null;
            }
            var folder = new DirectoryInfo(path);
            if (Names.Equals(folder.Name, "data"))
            {
                return FindIn(path, "") ?? FindIn(path, Extracted);
            }
            if (Names.Equals(folder.Name, "qb_scripts") && folder.Parent is { } pre)
            {
                folder = pre;
            }
            if (Names.Equals(folder.Name, "pre") && folder.Parent is { } data && Names.Equals(data.Name, "data"))
            {
                return FindIn(data.FullName, Extracted);
            }

            // The original Windows disc install exposes Installed/<title>/Game; installed copies can start at Game.
            string? found = null;
            foreach (var prefix in new[] { "data/", "Game/data/", "Installed/Tony Hawk's Underground 2/Game/data/" })
            {
                var candidate = FindIn(path, prefix) ?? FindIn(path, prefix + Extracted);
                if (candidate == null)
                {
                    continue;
                }
                if (found != null)
                {
                    return null;
                }
                found = candidate;
            }
            return found;
        }
        catch (Exception error) when (IsSourceFailure(error)) { return null; }
    }

    /// <summary>Returns the physical install data directory for an exact direct or extracted manifest path.</summary>
    internal static string? FindDataDirectory(string manifestPath) => ManifestOwner(manifestPath)?.DataDirectory;

    private static (string DataDirectory, bool IsExtracted)? ManifestOwner(string path)
    {
        var file = new FileInfo(path);
        if (!Names.Equals(file.Name, "Levels.qb") || file.Directory is not { Parent: { } scripts } game
            || !Names.Equals(game.Name, "game") || !Names.Equals(scripts.Name, "scripts")
            || scripts.Parent is not { } source)
        {
            return null;
        }
        if (Names.Equals(source.Name, "data"))
        {
            return (source.FullName, false);
        }
        return Names.Equals(source.Name, "qb_scripts") && source.Parent is { Parent: { } data } pre
            && Names.Equals(pre.Name, "pre") && Names.Equals(data.Name, "data") ? (data.FullName, true) : null;
    }

    private static string? FindIn(string directory, string prefix)
    {
        var path = FileSystemAssetSource.FindRelativeFile(directory, prefix + Levels);
        if (path == null || ManifestOwner(path) is not { } owner)
        {
            return null;
        }
        var menu = FileSystemAssetSource.FindRelativeFile(directory, prefix + Menu);
        return menu != null && Thug2XbxLevelScripts.HasRetailLengths(owner.IsExtracted, path, menu) ? path : null;
    }

    /// <summary>Reads names and default artwork in menu order. Each row uses the existing composed-scene resolver.</summary>
    internal static IReadOnlyList<Park> Read(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (FindManifest(input) is not { } levels || ManifestOwner(levels) is not { } owner)
            {
                return [];
            }
            var (data, extracted) = owner;
            var menu = FileSystemAssetSource.FindRelativeFile(data, (extracted ? Extracted : "") + Menu);
            if (menu == null || Thug2XbxLevelScripts.Read(extracted, levels, menu, token) is not { } scripts)
            {
                return [];
            }
            var parks = new List<Park>();
            foreach (var (index, entry) in scripts.ReadMenu(token).Index())
            {
                token.ThrowIfCancellationRequested();
                var definition = entry.Definition;
                if (definition.DisplayName is not { } name)
                {
                    continue;
                }
                var art = definition.LoadingScreen is { } image
                    ? FileSystemAssetSource.FindRelativeFile(data, $"images/{image}.img.xbx") : null;
                var stem = definition.LevelName;
                var sceneRoot = extracted ? "pre/" + Path.GetFileNameWithoutExtension(entry.ScenePreName) + "/" : "";
                AddVariant(false);
                if (!extracted)
                {
                    AddVariant(true);
                }

                void AddVariant(bool network)
                {
                    var selector = network ? stem + "_net" : stem;
                    var path = FileSystemAssetSource.FindRelativeFile(data, $"{sceneRoot}levels/{stem}/{selector}.scn.xbx");
                    if (path != null && Thug2XbxLevelManifest.TryResolve(path, scripts, out var scene, token)
                        && scene != null)
                    {
                        parks.Add(new(name, selector, scene.LevelScenePath, scene.SkyScenePath, art, network, index));
                    }
                }
            }
            return parks;
        }
        catch (Exception error) when (IsSourceFailure(error)) { return []; }
    }

    private static bool IsSourceFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or OverflowException or IndexOutOfRangeException or KeyNotFoundException;
}

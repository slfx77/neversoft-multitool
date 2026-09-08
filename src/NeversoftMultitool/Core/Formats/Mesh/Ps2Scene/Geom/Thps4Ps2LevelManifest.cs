using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Resolves THPS4 PS2's authored level, sky, and optional park-editor
///     shell relationship from the shipping <c>SKATE4/Scripts/Levels.qb</c>.
///     The loose GEOM files carry no ownership field of their own: Motox, for
///     example, deliberately loads Hof's sky, while Can_Sky and Pink_Sky are
///     unreferenced residue.
/// </summary>
internal static partial class Thps4Ps2LevelManifest
{
    private const string SceneSuffix = ".geom.ps2";

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    ///     Resolves only the canonical loose runtime layout beneath one
    ///     <c>SKATE4</c> root. Every referenced scene must be the unique exact
    ///     <c>Levels/name/name.geom.ps2</c> member of that same build; missing,
    ///     ambiguous, malformed, selected-sky, and source-tree inputs decline
    ///     composition instead of falling back to basename guesses.
    /// </summary>
    internal static bool TryResolve(
        string scenePath,
        out Resolved? resolved,
        CancellationToken cancellationToken = default)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
        {
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullScenePath = Path.GetFullPath(scenePath);
            var sceneName = Path.GetFileName(fullScenePath);
            if (!TryStripSceneSuffix(sceneName, out var sceneStem))
            {
                return false;
            }

            var ownerDirectory = Path.GetDirectoryName(fullScenePath);
            var levelsDirectory = ownerDirectory == null ? null : Path.GetDirectoryName(ownerDirectory);
            var skate4Root = levelsDirectory == null ? null : Path.GetDirectoryName(levelsDirectory);
            if (ownerDirectory == null || levelsDirectory == null || skate4Root == null
                || !Path.GetFileName(ownerDirectory).Equals(sceneStem, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(levelsDirectory).Equals("Levels", StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(skate4Root).Equals("SKATE4", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var scriptsDirectory = FindUniqueChildDirectory(
                skate4Root, "Scripts", cancellationToken);
            var manifestPath = scriptsDirectory == null
                ? null
                : FindUniqueChildFile(scriptsDirectory, "Levels.qb", cancellationToken);
            if (manifestPath == null)
            {
                return false;
            }

            var manifest = QbFile.Parse(manifestPath);
            if (!TryParse(manifest, out var entries)
                || !entries.TryGetValue(sceneStem, out var entry))
            {
                return false;
            }

            var authoredLevelPath = FindUniqueScene(
                levelsDirectory, entry.LevelName, cancellationToken);
            if (authoredLevelPath == null || !PathsEqual(authoredLevelPath, fullScenePath))
            {
                return false;
            }

            var skyPath = entry.SkyName == null
                ? null
                : FindUniqueScene(levelsDirectory, entry.SkyName, cancellationToken);
            if (entry.SkyName != null && skyPath == null)
            {
                return false;
            }

            var shellPath = entry.OuterShellName == null
                ? null
                : FindUniqueScene(levelsDirectory, entry.OuterShellName, cancellationToken);
            if (entry.OuterShellName != null && shellPath == null)
            {
                return false;
            }

            resolved = new Resolved(
                entry,
                manifestPath,
                authoredLevelPath,
                skyPath,
                shellPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException
                                       or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Reuses the byte-identical THPS4 PC/PS2 ownership grammar, then adds
    ///     the PS2 resolver's unique-structure invariant. Duplicate structures
    ///     or level owners cannot choose a filesystem scene by enumeration
    ///     order.
    /// </summary>
    internal static bool TryParse(
        QbFile qb,
        out IReadOnlyDictionary<string, Entry> entries)
    {
        entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        if (!Thps4PcLevelManifest.TryParse(qb, out var sharedEntries))
        {
            return false;
        }

        var parsed = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var structures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shared in sharedEntries.Values)
        {
            if (!structures.Add(shared.StructureName)
                || !parsed.TryAdd(shared.LevelName, new Entry(
                    shared.StructureName,
                    shared.LevelName,
                    shared.SkyName,
                    shared.OuterShellName)))
            {
                return false;
            }
        }

        entries = parsed;
        return parsed.Count > 0;
    }

    private static string? FindUniqueScene(
        string levelsDirectory,
        string assetName,
        CancellationToken cancellationToken)
    {
        var directory = FindUniqueChildDirectory(
            levelsDirectory, assetName, cancellationToken);
        return directory == null
            ? null
            : FindUniqueChildFile(directory, assetName + SceneSuffix, cancellationToken);
    }

    private static string? FindUniqueChildDirectory(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.EnumerateDirectories(directory), name, cancellationToken);
    }

    private static string? FindUniqueChildFile(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.EnumerateFiles(directory), name, cancellationToken);
    }

    /// <summary>
    ///     Selects one exact case-insensitive owner from an already bounded
    ///     directory inventory. Kept independently testable because Windows'
    ///     default filesystem cannot materialize the case-variant duplicate
    ///     names that must still fail closed on case-sensitive hosts.
    /// </summary>
    internal static string? SelectUniqueOwnedPath(
        IEnumerable<string> candidates,
        string name,
        CancellationToken cancellationToken = default)
    {
        var matches = new List<string>(2);
        foreach (var path in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(path);
            }

            if (matches.Count == 2)
            {
                break;
            }
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    private static bool TryStripSceneSuffix(string fileName, out string stem)
    {
        stem = string.Empty;
        if (fileName.Length <= SceneSuffix.Length
            || !fileName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        stem = fileName[..^SceneSuffix.Length];
        return IsIdentifier(stem);
    }

    private static bool IsIdentifier(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
               && value.Length <= 128
               && value.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), PathComparison);
    }

    internal sealed record Entry(
        string StructureName,
        string LevelName,
        string? SkyName,
        string? OuterShellName);

    internal sealed record Resolved(
        Entry ManifestEntry,
        string ManifestPath,
        string LevelScenePath,
        string? SkyScenePath,
        string? OuterShellScenePath);
}

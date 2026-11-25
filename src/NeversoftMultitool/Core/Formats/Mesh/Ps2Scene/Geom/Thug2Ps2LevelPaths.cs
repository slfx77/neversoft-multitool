// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Locates the exact loose or archived owner of an Underground 2 PS2 park and its authored sky.</summary>
internal static class Thug2Ps2LevelPaths
{
    private const string SceneSuffix = ".geom.ps2";
    private const string LevelsManifestName = "levels.qb";
    private const string MenuManifestName = "gamemenu_levelselect.qb";

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    ///     Classifies the immediate <c>DATAP/levels/owner</c> GEOM tree without
    ///     reading either manifest. This deliberately includes authored skies,
    ///     editor data, and other non-owner controls so callers can terminally
    ///     reject a failed THUG2 ownership check instead of falling through to a
    ///     permissive same-stem heuristic.
    /// </summary>
    internal static bool IsCanonicalLevelTreeScenePath(string scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return false;
        }

        try
        {
            return TryDescribeCanonicalScenePath(
                Path.GetFullPath(scenePath),
                out _,
                out _,
                out _,
                out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Returns true when a structurally canonical loose-tree path also sits
    ///     beneath a THUG2-shaped manifest root. One surviving manifest
    ///     is enough to identify a damaged shipping root so collision callers can
    ///     reject it terminally; a context-free custom DATAP/levels tree remains
    ///     eligible for the ordinary exact-stem companion behavior.
    /// </summary>
    internal static bool HasCanonicalManifestAnchor(
        string scenePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryDescribeCanonicalScenePath(
                    Path.GetFullPath(scenePath),
                    out var dataRoot,
                    out _,
                    out _,
                    out _)
                || !Directory.Exists(dataRoot))
            {
                return false;
            }

            foreach (var scriptsDirectory in Directory.EnumerateDirectories(dataRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Path.GetFileName(scriptsDirectory).Equals(
                        "scripts", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var gameDirectory in Directory.EnumerateDirectories(scriptsDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Path.GetFileName(gameDirectory).Equals(
                            "game", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (HasChildFileNamed(
                            gameDirectory, LevelsManifestName, cancellationToken))
                    {
                        return true;
                    }

                    foreach (var menuDirectory in Directory.EnumerateDirectories(gameDirectory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (Path.GetFileName(menuDirectory).Equals(
                                "menu", StringComparison.OrdinalIgnoreCase)
                            && HasChildFileNamed(
                                menuDirectory, MenuManifestName, cancellationToken))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static (string? Levels, string? Menu) FindManifests(string dataRoot, CancellationToken cancellationToken)
    {
        var scriptsDirectory = FindUniqueChildDirectory(
            dataRoot, "scripts", cancellationToken);
        var gameDirectory = scriptsDirectory == null
            ? null
            : FindUniqueChildDirectory(scriptsDirectory, "game", cancellationToken);
        var levelsManifestPath = gameDirectory == null
            ? null
            : FindUniqueChildFile(
                gameDirectory, LevelsManifestName, cancellationToken);
        var menuDirectory = gameDirectory == null
            ? null
            : FindUniqueChildDirectory(gameDirectory, "menu", cancellationToken);
        var menuManifestPath = menuDirectory == null
            ? null
            : FindUniqueChildFile(
                menuDirectory, MenuManifestName, cancellationToken);
        return (levelsManifestPath, menuManifestPath);
    }

    internal static bool TryDescribeCanonicalArchiveScene(
        ArchiveAssetSource source,
        out string levelStem,
        out bool isNetworkVariant)
    {
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (source.Backend.Type != ArchiveAssetType.Wad
            || source.Backend.FileSystem.NestingDepth != 0
            || !Path.GetFileName(source.Backend.ArchivePath)
                .Equals("DATAP.WAD", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = NormalizeArchivePath(source.Entry.FullName)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && TryStripSceneSuffix(parts[2], out levelStem, out isNetworkVariant)
               && parts[1].Equals(levelStem, StringComparison.OrdinalIgnoreCase);
    }

    internal static string ArchiveScenePath(string assetName, bool isNetworkVariant)
    {
        return $"levels/{assetName}/{assetName}" +
               (isNetworkVariant ? "_net" : string.Empty) + SceneSuffix;
    }

    internal static ArchiveEntry? FindUniqueArchiveEntry(
        IEnumerable<ArchiveEntry> entries,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        ArchiveEntry? match = null;
        var normalizedExpected = NormalizeArchivePath(expectedPath);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NormalizeArchivePath(entry.FullName).Equals(
                    normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = entry;
        }

        return match;
    }

    internal static string NormalizeArchivePath(string value)
    {
        return value.Replace('\\', '/').Trim('/');
    }

    internal static bool TryDescribeCanonicalScenePath(
        string fullScenePath,
        out string dataRoot,
        out string levelsDirectory,
        out string levelStem,
        out bool isNetworkVariant)
    {
        dataRoot = string.Empty;
        levelsDirectory = string.Empty;
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (!TryStripSceneSuffix(
                Path.GetFileName(fullScenePath), out levelStem, out isNetworkVariant))
        {
            return false;
        }

        var ownerDirectory = Path.GetDirectoryName(fullScenePath);
        var candidateLevels = ownerDirectory == null
            ? null
            : Path.GetDirectoryName(ownerDirectory);
        var candidateDataRoot = candidateLevels == null
            ? null
            : Path.GetDirectoryName(candidateLevels);
        if (ownerDirectory == null || candidateLevels == null || candidateDataRoot == null
            || !Path.GetFileName(ownerDirectory).Equals(
                levelStem, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateLevels).Equals(
                "levels", StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateDataRoot).Equals(
                "DATAP", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        dataRoot = candidateDataRoot;
        levelsDirectory = candidateLevels;
        return true;
    }

    internal static string? FindUniqueScene(
        string levelsDirectory,
        string assetName,
        bool isNetworkVariant,
        CancellationToken cancellationToken)
    {
        var directory = FindUniqueChildDirectory(
            levelsDirectory, assetName, cancellationToken);
        var fileName = assetName
                       + (isNetworkVariant ? "_net" : string.Empty)
                       + SceneSuffix;
        return directory == null
            ? null
            : FindUniqueChildFile(directory, fileName, cancellationToken);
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

    private static bool HasChildFileNamed(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string? SelectUniqueOwnedPath(
        IEnumerable<string> candidates,
        string name,
        CancellationToken cancellationToken = default)
    {
        string? match = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.GetFileName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    private static bool TryStripSceneSuffix(
        string fileName,
        out string levelStem,
        out bool isNetworkVariant)
    {
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (fileName.Length <= SceneSuffix.Length
            || !fileName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        levelStem = fileName[..^SceneSuffix.Length];
        const string netSuffix = "_net";
        if (levelStem.EndsWith(netSuffix, StringComparison.OrdinalIgnoreCase))
        {
            levelStem = levelStem[..^netSuffix.Length];
            isNetworkVariant = true;
        }

        return IsIdentifier(levelStem);
    }

    private static bool IsIdentifier(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
               && value.Length <= 128
               && value.All(static character =>
                   char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    internal static bool PathsEqual(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), PathComparison);
    }
}

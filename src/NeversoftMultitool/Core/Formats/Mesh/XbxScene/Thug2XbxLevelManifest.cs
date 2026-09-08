using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Resolves the fifteen shipping THUG2 Xbox/Windows main scenes and their
///     authored, unsuffixed skies. These scene files contain no ownership link,
///     so the join is enabled only beneath one of the three audited final-build
///     layouts and only when both shipping QB files match that layout's exact
///     content fingerprint.
/// </summary>
internal static class Thug2XbxLevelManifest
{
    private const string SceneSuffix = ".scn.xbx";
    private const string TextureSuffix = ".tex.xbx";
    private const string CollisionSuffix = ".col.xbx";

    private static readonly string[] ShippingLevelNames =
    [
        "TR", "BO", "BA", "BE", "AU", "NO", "ST", "SE",
        "SE2", "SC", "PH", "DJ", "LA", "CA", "AP"
    ];

    private static readonly BuildProfile[] BuildProfiles =
    [
        new(
            Layout.XboxExtractedPre,
            "thug2_xbox_final_extracted_pre",
            40_602,
            "573DE1EFBA93FC5A88EC34E25979745B77F2E62FE9FD4E6C7DD60A846042656F",
            56_196,
            "646DCAD2D372576BF363749178C71F3515B9FDE94ACEC220C8246E724D07AE17"),
        new(
            Layout.WindowsExtractedPre,
            "thug2_windows_final_extracted_pre",
            39_707,
            "05FD27EB295BA535CF46CCA8CCF890C2388EF1FA4C7294DBC9F4703EEDE379D8",
            55_991,
            "687A49F5E2B0A6ED0DCEC13D3D17136DE983D174F0F69A692F15368B672B4CDC"),
        new(
            Layout.WindowsDirect,
            "thug2_windows_final_direct",
            40_644,
            "3E684EF9220C88E727B4FD73D2BC9FC438085094B8384C19891C8376C45B3FF5",
            56_287,
            "E7AA225C4A85F64953519DCD27FECBDDBBD9E404809DB340E2C250A770F62295")
    ];

    /// <summary>
    ///     Identifies the authored THUG2 scene namespace without trusting the
    ///     manifests' contents. Callers use this as a terminal gate: a damaged,
    ///     ambiguous, sky, or residue member must not fall through to generic
    ///     same-stem collision inference.
    /// </summary>
    internal static bool IsCanonicalSceneCandidate(
        AssetSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.FileSystemPath is not { } scenePath)
        {
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TryDescribeScenePath(
                       Path.GetFullPath(scenePath),
                       out var location)
                   && HasManifestDirectoryAnchor(location, cancellationToken);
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

    /// <summary>
    ///     Resolves one exact shipping main. Direct Windows <c>_net</c> mains
    ///     retain their variant texture/collision while deliberately sharing the
    ///     ordinary authored sky; extracted PRE owners contain normal mains only.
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
            if (!TryDescribeScenePath(fullScenePath, out var location)
                || !TryStripMainSceneName(
                    Path.GetFileName(fullScenePath),
                    out var levelName,
                    out var isNetworkVariant)
                || !Path.GetFileName(location.OwnerDirectory).Equals(
                    levelName, StringComparison.OrdinalIgnoreCase)
                || (location.IsExtractedPre && isNetworkVariant)
                || !ShippingLevelNames.Contains(
                    levelName, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Every ancestor participating in ownership must itself be unique
            // under ordinal-ignore-case lookup. Otherwise two case-distinct
            // trees can each appear self-consistent on a case-sensitive host.
            var dataParent = Path.GetDirectoryName(location.DataDirectory);
            var ownedDataDirectory = dataParent == null
                ? null
                : FindUniqueChildDirectory(dataParent, "data", cancellationToken);
            var ownedLevelsDirectory = location.IsExtractedPre
                ? FindUniqueChildDirectory(
                    location.ScenePackageDirectory!, "levels", cancellationToken)
                : FindUniqueChildDirectory(
                    location.DataDirectory, "levels", cancellationToken);
            var ownedOwnerDirectory = FindUniqueChildDirectory(
                location.LevelsDirectory, levelName, cancellationToken);
            if (ownedDataDirectory == null
                || ownedLevelsDirectory == null
                || ownedOwnerDirectory == null
                || !PathsEqual(ownedDataDirectory, location.DataDirectory)
                || !PathsEqual(ownedLevelsDirectory, location.LevelsDirectory)
                || !PathsEqual(ownedOwnerDirectory, location.OwnerDirectory))
            {
                return false;
            }

            if (location.IsExtractedPre)
            {
                var ownedPreDirectory = FindUniqueChildDirectory(
                    location.DataDirectory, "pre", cancellationToken);
                var ownedScenePackage = FindUniqueChildDirectory(
                    location.PreDirectory!, levelName + "scn", cancellationToken);
                if (ownedPreDirectory == null
                    || ownedScenePackage == null
                    || !PathsEqual(ownedPreDirectory, location.PreDirectory!)
                    || !PathsEqual(
                        ownedScenePackage, location.ScenePackageDirectory!))
                {
                    return false;
                }
            }

            if (!TryFindManifestPair(
                    location,
                    cancellationToken,
                    out var levelsManifestPath,
                    out var menuManifestPath)
                || levelsManifestPath == null
                || menuManifestPath == null
                || !TryMatchBuildProfile(
                    location,
                    levelsManifestPath,
                    menuManifestPath,
                    cancellationToken,
                    out var profile)
                || profile == null)
            {
                return false;
            }

            var expectedMainName = levelName
                                   + (isNetworkVariant ? "_net" : string.Empty)
                                   + SceneSuffix;
            var expectedMain = FindUniqueChildFile(
                location.OwnerDirectory, expectedMainName, cancellationToken);
            if (expectedMain == null || !PathsEqual(expectedMain, fullScenePath))
            {
                return false;
            }

            var skyName = levelName + "_Sky";
            var skyDirectory = FindUniqueChildDirectory(
                location.LevelsDirectory, skyName, cancellationToken);
            var skyScenePath = skyDirectory == null
                ? null
                : FindUniqueChildFile(
                    skyDirectory, skyName + SceneSuffix, cancellationToken);
            var levelTexturePath = FindUniqueChildFile(
                location.OwnerDirectory,
                levelName + (isNetworkVariant ? "_net" : string.Empty) + TextureSuffix,
                cancellationToken);
            var skyTexturePath = skyDirectory == null
                ? null
                : FindUniqueChildFile(
                    skyDirectory, skyName + TextureSuffix, cancellationToken);
            if (skyScenePath == null || levelTexturePath == null || skyTexturePath == null)
            {
                return false;
            }

            var collisionPath = location.IsExtractedPre
                ? FindExtractedCollision(location, levelName, cancellationToken)
                : FindUniqueChildFile(
                    location.OwnerDirectory,
                    levelName + (isNetworkVariant ? "_net" : string.Empty) + CollisionSuffix,
                    cancellationToken);

            resolved = new Resolved(
                new Entry("Level_" + levelName.ToUpperInvariant(), levelName, skyName),
                profile.Layout,
                profile.BuildLabel,
                levelsManifestPath,
                menuManifestPath,
                expectedMain,
                skyScenePath,
                levelTexturePath,
                skyTexturePath,
                collisionPath,
                isNetworkVariant);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException
                                       or NotSupportedException or OverflowException
                                       or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static string? FindExtractedCollision(
        SceneLocation location,
        string levelName,
        CancellationToken cancellationToken)
    {
        var collisionPackage = FindUniqueChildDirectory(
            location.PreDirectory!, levelName + "col", cancellationToken);
        var collisionLevels = collisionPackage == null
            ? null
            : FindUniqueChildDirectory(
                collisionPackage, "levels", cancellationToken);
        var collisionOwner = collisionLevels == null
            ? null
            : FindUniqueChildDirectory(
                collisionLevels, levelName, cancellationToken);
        return collisionOwner == null
            ? null
            : FindUniqueChildFile(
                collisionOwner, levelName + CollisionSuffix, cancellationToken);
    }

    private static bool TryMatchBuildProfile(
        SceneLocation location,
        string levelsManifestPath,
        string menuManifestPath,
        CancellationToken cancellationToken,
        out BuildProfile? profile)
    {
        profile = null;
        cancellationToken.ThrowIfCancellationRequested();
        var levelsBytes = File.ReadAllBytes(levelsManifestPath);
        cancellationToken.ThrowIfCancellationRequested();
        var menuBytes = File.ReadAllBytes(menuManifestPath);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var candidate in BuildProfiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidateIsDirect = candidate.Layout == Layout.WindowsDirect;
            if (candidateIsDirect != !location.IsExtractedPre
                || levelsBytes.Length != candidate.LevelsLength
                || menuBytes.Length != candidate.MenuLength
                || !HasSha256(levelsBytes, candidate.LevelsSha256)
                || !HasSha256(menuBytes, candidate.MenuSha256))
            {
                continue;
            }

            if (profile != null)
            {
                return false;
            }

            profile = candidate;
        }

        return profile != null;
    }

    private static bool HasSha256(byte[] bytes, string expectedHex)
    {
        return Convert.ToHexString(SHA256.HashData(bytes))
            .Equals(expectedHex, StringComparison.Ordinal);
    }

    private static bool TryFindManifestPair(
        SceneLocation location,
        CancellationToken cancellationToken,
        out string? levelsPath,
        out string? menuPath)
    {
        levelsPath = null;
        menuPath = null;
        var manifestRoot = location.IsExtractedPre
            ? FindUniqueChildDirectory(
                location.PreDirectory!, "qb_scripts", cancellationToken)
            : location.DataDirectory;
        var scripts = manifestRoot == null
            ? null
            : FindUniqueChildDirectory(manifestRoot, "scripts", cancellationToken);
        var game = scripts == null
            ? null
            : FindUniqueChildDirectory(scripts, "game", cancellationToken);
        if (game == null)
        {
            return false;
        }

        levelsPath = FindUniqueChildFile(game, "Levels.qb", cancellationToken);
        var menu = FindUniqueChildDirectory(game, "menu", cancellationToken);
        menuPath = menu == null
            ? null
            : FindUniqueChildFile(
                menu, "gamemenu_levelselect.qb", cancellationToken);
        return levelsPath != null && menuPath != null;
    }

    private static bool HasManifestDirectoryAnchor(
        SceneLocation location,
        CancellationToken cancellationToken)
    {
        var roots = location.IsExtractedPre
            ? EnumerateNamedDirectories(
                location.PreDirectory!, "qb_scripts", cancellationToken)
            : new[] { location.DataDirectory };
        foreach (var root in roots)
        {
            foreach (var scripts in EnumerateNamedDirectories(
                         root, "scripts", cancellationToken))
            {
                if (EnumerateNamedDirectories(
                        scripts, "game", cancellationToken).Any())
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateNamedDirectories(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (var candidate in Directory.EnumerateDirectories(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(candidate).Equals(
                    name, StringComparison.OrdinalIgnoreCase))
            {
                yield return candidate;
            }
        }
    }

    private static bool TryDescribeScenePath(
        string scenePath,
        out SceneLocation location)
    {
        location = default;
        var sceneName = Path.GetFileName(scenePath);
        if (sceneName.Length <= SceneSuffix.Length
            || !sceneName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var ownerDirectory = Path.GetDirectoryName(scenePath);
        var levelsDirectory = ownerDirectory == null
            ? null
            : Path.GetDirectoryName(ownerDirectory);
        if (ownerDirectory == null || levelsDirectory == null
                                   || !Path.GetFileName(levelsDirectory).Equals(
                                       "levels", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parent = Path.GetDirectoryName(levelsDirectory);
        if (parent == null)
        {
            return false;
        }

        if (Path.GetFileName(parent).Equals("data", StringComparison.OrdinalIgnoreCase))
        {
            location = new SceneLocation(
                ownerDirectory, levelsDirectory, parent, null, null, false);
            return true;
        }

        var preDirectory = Path.GetDirectoryName(parent);
        var dataDirectory = preDirectory == null
            ? null
            : Path.GetDirectoryName(preDirectory);
        if (preDirectory == null || dataDirectory == null
                                 || !Path.GetFileName(preDirectory).Equals(
                                     "pre", StringComparison.OrdinalIgnoreCase)
                                 || !Path.GetFileName(dataDirectory).Equals(
                                     "data", StringComparison.OrdinalIgnoreCase)
                                 || !Path.GetFileName(parent).EndsWith(
                                     "scn", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        location = new SceneLocation(
            ownerDirectory, levelsDirectory, dataDirectory, preDirectory, parent, true);
        return true;
    }

    private static bool TryStripMainSceneName(
        string fileName,
        out string levelName,
        out bool isNetworkVariant)
    {
        levelName = string.Empty;
        isNetworkVariant = false;
        if (fileName.Length <= SceneSuffix.Length
            || !fileName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        levelName = fileName[..^SceneSuffix.Length];
        const string networkSuffix = "_net";
        if (levelName.EndsWith(networkSuffix, StringComparison.OrdinalIgnoreCase))
        {
            levelName = levelName[..^networkSuffix.Length];
            isNetworkVariant = true;
        }

        return levelName.Length is > 0 and <= 128
               && levelName.All(static character =>
                   char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    private static string? FindUniqueChildDirectory(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.Exists(directory)
                ? Directory.EnumerateDirectories(directory)
                : [],
            name,
            cancellationToken);
    }

    private static string? FindUniqueChildFile(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory)
                : [],
            name,
            cancellationToken);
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
            if (!Path.GetFileName(candidate).Equals(
                    name, StringComparison.OrdinalIgnoreCase))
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

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    internal enum Layout
    {
        XboxExtractedPre,
        WindowsExtractedPre,
        WindowsDirect
    }

    internal sealed record Entry(
        string StructureName,
        string LevelName,
        string SkyName);

    internal sealed record Resolved(
        Entry ManifestEntry,
        Layout SourceLayout,
        string BuildLabel,
        string LevelsManifestPath,
        string MenuManifestPath,
        string LevelScenePath,
        string SkyScenePath,
        string LevelTexturePath,
        string SkyTexturePath,
        string? CollisionPath,
        bool IsNetworkVariant);

    private sealed record BuildProfile(
        Layout Layout,
        string BuildLabel,
        int LevelsLength,
        string LevelsSha256,
        int MenuLength,
        string MenuSha256);

    private readonly record struct SceneLocation(
        string OwnerDirectory,
        string LevelsDirectory,
        string DataDirectory,
        string? PreDirectory,
        string? ScenePackageDirectory,
        bool IsExtractedPre);
}

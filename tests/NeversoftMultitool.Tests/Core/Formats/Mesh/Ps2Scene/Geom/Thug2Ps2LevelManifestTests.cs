using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Thug2Ps2LevelManifestTests(TestPaths paths)
{
    private const string Build =
        "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";

    private const string SceneSuffix = ".geom.ps2";

    private const string LevelsManifestName = "levels.qb";
    private const string MenuManifestName = "gamemenu_levelselect.qb";

    private static readonly string[] ShippingLevels =
    [
        "TR", "BO", "BA", "BE", "AU", "NO", "ST", "SE",
        "SE2", "SC", "PH", "DJ", "LA", "CA", "AP"
    ];

    [Fact]
    public void CanonicalClassifier_RequiresImmediateDataTreeAndMatchingOwner()
    {
        var root = Path.Combine(Path.GetTempPath(), "thug2-manifest-classifier");
        Assert.True(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "DATAP", "levels", "TR", "TR.geom.ps2")));
        Assert.True(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "datap", "LEVELS", "TR_Sky", "TR_Sky_net.GEOM.PS2")));

        Assert.False(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "DATAP", "pre", "TRscn", "levels", "TR", "TR.geom.ps2")));
        Assert.False(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "DATAP", "levels", "TR", "BO.geom.ps2")));
        Assert.False(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "DATA", "levels", "TR", "TR.geom.ps2")));
        Assert.False(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(
            Path.Combine(root, "DATAP", "levels", "TR", "TR.col.ps2")));
        Assert.False(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(string.Empty));
    }

    [Fact]
    public void ManifestAnchor_RequiresRealManifestContextAndPropagatesCancellation()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"nmt-thug2-manifest-anchor-{Guid.NewGuid():N}");
        var scene = Path.Combine(root, "DATAP", "levels", "TR", "TR.geom.ps2");
        var levelsManifest = Path.Combine(
            root, "DATAP", "scripts", "game", "levels.qb");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(scene)!);
            File.WriteAllBytes(scene, []);
            Assert.False(Thug2Ps2LevelManifest.HasCanonicalManifestAnchor(scene, cancellationToken: TestContext.Current.CancellationToken));

            Directory.CreateDirectory(Path.GetDirectoryName(levelsManifest)!);
            File.WriteAllBytes(levelsManifest, [0x00]);
            Assert.True(Thug2Ps2LevelManifest.HasCanonicalManifestAnchor(scene, cancellationToken: TestContext.Current.CancellationToken));

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                Thug2Ps2LevelManifest.HasCanonicalManifestAnchor(
                    scene, cancelled.Token));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void TryParseMenu_RequiresExactShippingDeveloperAndDynamicSet()
    {
        var valid = BuildMenu();
        Assert.True(Thug2Ps2LevelManifest.TryParseMenu(
            valid, out var entries, TestContext.Current.CancellationToken));
        Assert.Equal(18, entries.Count);
        Assert.Equal(15, entries.Count(static entry =>
            entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.Shipping));
        Assert.Equal(2, entries.Count(static entry =>
            entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.DeveloperOnly));
        Assert.Single(entries, static entry =>
            entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.Dynamic);

        Assert.False(Thug2Ps2LevelManifest.TryParseMenu(
            BuildMenu(true),
            out entries,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);

        Assert.False(Thug2Ps2LevelManifest.TryParseMenu(
            BuildMenu(omitDeveloperMarker: true),
            out entries,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);

        Assert.False(Thug2Ps2LevelManifest.TryParseMenu(
            BuildMenu(markShippingAsDeveloper: true),
            out entries,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);

        Assert.False(Thug2Ps2LevelManifest.TryParseMenu(
            BuildMenu(useUnknownDynamicLoader: true),
            out entries,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);
    }

    [Fact]
    public void MenuAndOwnerSelectors_PropagateCancellationAndRejectAmbiguity()
    {
        var first = Path.Combine("build", "DATAP", "levels", "TR");
        var duplicate = Path.Combine("build", "DATAP", "levels", "tr");
        Assert.Null(Thug2Ps2LevelManifest.SelectUniqueOwnedPath([], "TR", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(first, Thug2Ps2LevelManifest.SelectUniqueOwnedPath([first], "tr", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(Thug2Ps2LevelManifest.SelectUniqueOwnedPath(
            [first, duplicate], "TR", cancellationToken: TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            Thug2Ps2LevelManifest.TryParseMenu(
                BuildMenu(), out _, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            Thug2Ps2LevelManifest.SelectUniqueOwnedPath(
                [first], "TR", cancelled.Token));
    }

    [CorpusFact]
    public void CorpusManifests_HaveExactEnvelopeHashAndSemanticIntersection()
    {
        var manifests = FindShippingManifests();
        Assert.SkipWhen(manifests == null, "THUG2 PS2 shipping manifests are not available");
        var levelsBytes = File.ReadAllBytes(manifests.Levels);
        var menuBytes = File.ReadAllBytes(manifests.Menu);

        Assert.Equal(Thug2Ps2LevelManifest.ShippingLevelsManifestLength, levelsBytes.Length);
        Assert.Equal(
            "7EAACDB65B6FFBC7A656558C1C5A87E267263605A805E41FE0C0A3A7081ABC7D",
            Convert.ToHexString(SHA256.HashData(levelsBytes)));
        Assert.Equal(Thug2Ps2LevelManifest.ShippingMenuManifestLength, menuBytes.Length);
        Assert.Equal(
            "BA3A610D0DACA13A3217669AD8477DE68ADF2958EC96970389A095CFEC4F1BCA",
            Convert.ToHexString(SHA256.HashData(menuBytes)));

        var levelsQb = QbFile.ParseLegacyFastBranches(
            levelsBytes, Path.GetFileName(manifests.Levels));
        var menuQb = QbFile.ParseLegacyFastBranches(
            menuBytes, Path.GetFileName(manifests.Menu));
        Assert.Equal(33, levelsQb.ScriptCount);
        Assert.Equal(97, levelsQb.GlobalCount);
        Assert.Equal(levelsBytes.Length - 1, levelsQb.Tokens[^1].Offset);
        Assert.Equal(64, menuQb.ScriptCount);
        Assert.Equal(27, menuQb.GlobalCount);
        Assert.Equal(menuBytes.Length - 1, menuQb.Tokens[^1].Offset);

        Assert.True(Thug2Ps2LevelManifest.TryParseMenu(
            menuQb, out var menuEntries, TestContext.Current.CancellationToken));
        Assert.Equal(
            ShippingLevels.Select(static level => "Load_" + level).ToArray(),
            menuEntries
                .Where(static entry =>
                    entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.Shipping)
                .Select(static entry => entry.LoadScriptName)
                .ToArray());
        Assert.Equal(
            ["Load_Default", "Load_TestLevel"],
            menuEntries
                .Where(static entry =>
                    entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.DeveloperOnly)
                .Select(static entry => entry.LoadScriptName)
                .ToArray());
        Assert.Equal(
            "load_sk5ed_gameplay",
            Assert.Single(menuEntries, static entry =>
                    entry.Kind == Thug2Ps2LevelManifest.MenuEntryKind.Dynamic)
                .LoadScriptName);

        Assert.True(Thug2Ps2LevelManifest.TryBuildEntries(
            levelsQb,
            menuQb,
            out var entries,
            TestContext.Current.CancellationToken));
        Assert.Equal(15, entries.Count);
        Assert.Equal(ShippingLevels, entries.Select(static entry => entry.LevelName));
        Assert.All(entries, static entry =>
        {
            Assert.Equal(entry.LevelName + "_Sky", entry.SkyName, true);
            Assert.Equal(entry.LevelName + "scn.pre", entry.ScenePreName, true);
            Assert.Equal(entry.LevelName + "col.pre", entry.CollisionPreName, true);
        });
    }

    [CorpusFact]
    public void CorpusLooseTree_RecognizesNinetyButResolvesOnlyThirtyShippingMains()
    {
        var manifests = FindShippingManifests();
        Assert.SkipWhen(manifests == null, "THUG2 PS2 shipping manifests are not available");
        var levelsRoot = GetLevelsRoot(manifests.Levels);
        var scenes = Directory.EnumerateFiles(
                levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(
                SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(90, scenes.Length);
        Assert.All(scenes, static path => Assert.True(
            Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(path)));

        var resolved = scenes
            .Select(path => (
                Path: path,
                Success: Thug2Ps2LevelManifest.TryResolve(
                    path, out var ownership, TestContext.Current.CancellationToken),
                Ownership: ownership))
            .Where(static candidate => candidate.Success)
            .ToArray();
        Assert.Equal(30, resolved.Length);
        Assert.Equal(15, resolved.Count(static candidate =>
            candidate.Ownership!.IsNetworkVariant));
        Assert.Equal(15, resolved.Count(static candidate =>
            !candidate.Ownership!.IsNetworkVariant));
        Assert.Equal(
            ShippingLevels.Order(StringComparer.OrdinalIgnoreCase),
            resolved.Select(static candidate =>
                    candidate.Ownership!.ManifestEntry.LevelName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(resolved, static candidate =>
        {
            Assert.DoesNotContain(
                "_net.geom.ps2",
                candidate.Ownership!.SkyScenePath,
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(
                candidate.Ownership.ManifestEntry.SkyName + SceneSuffix,
                Path.GetFileName(candidate.Ownership.SkyScenePath),
                true);
        });

        Assert.DoesNotContain(scenes, static path =>
            Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path))
                .Contains("sky", StringComparison.OrdinalIgnoreCase)
            && Thug2Ps2LevelManifest.TryResolve(path, out _));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            Thug2Ps2LevelManifest.TryResolve(
                resolved[0].Path, out _, cancelled.Token));
    }

    [CorpusFact]
    public void CorpusDatapWad_ResolvesTheSameThirtyShippingMainsByExactPath()
    {
        var buildRoot = FindBuildRoot();
        Assert.SkipWhen(buildRoot == null, "THUG2 PS2 final build is not available");
        var wadPath = Path.Combine(buildRoot, "DATAP.WAD");
        Assert.SkipWhen(!File.Exists(wadPath), "THUG2 PS2 DATAP.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            Assert.Equal(11_954, backend.Entries.Count);
            Assert.Equal(
                backend.Entries.Count,
                backend.Entries
                    .Select(static entry => NormalizeArchivePath(entry.FullName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());

            var scenes = backend.Entries
                .Where(static entry => IsDirectLevelAsset(entry.FullName, SceneSuffix))
                .OrderBy(static entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(90, scenes.Length);

            var resolved = scenes
                .Select(entry =>
                {
                    var source = new ArchiveAssetSource(backend, entry);
                    var success = Thug2Ps2LevelManifest.TryResolve(
                        source,
                        out var ownership,
                        TestContext.Current.CancellationToken);
                    return (Source: source, Success: success, Ownership: ownership);
                })
                .Where(static candidate => candidate.Success)
                .ToArray();

            Assert.Equal(30, resolved.Length);
            Assert.Equal(15, resolved.Count(static candidate =>
                candidate.Ownership!.IsNetworkVariant));
            Assert.Equal(15, resolved.Count(static candidate =>
                !candidate.Ownership!.IsNetworkVariant));
            Assert.Equal(
                ShippingLevels.Order(StringComparer.OrdinalIgnoreCase),
                resolved.Select(static candidate =>
                        candidate.Ownership!.ManifestEntry.LevelName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase));
            Assert.All(resolved, candidate =>
            {
                var ownership = candidate.Ownership!;
                var levelSource = Assert.IsType<ArchiveAssetSource>(ownership.LevelSource);
                var skySource = Assert.IsType<ArchiveAssetSource>(ownership.SkySource);
                Assert.Same(backend, levelSource.Backend);
                Assert.Same(backend, skySource.Backend);
                Assert.Same(candidate.Source.Entry, levelSource.Entry);
                Assert.Equal(
                    NormalizeArchivePath(candidate.Source.Entry.FullName),
                    ownership.LevelScenePath,
                    true);
                Assert.Equal(
                    $"levels/{ownership.ManifestEntry.SkyName}/" +
                    ownership.ManifestEntry.SkyName + SceneSuffix,
                    ownership.SkyScenePath,
                    true);
                Assert.DoesNotContain(
                    "_net.geom.ps2",
                    ownership.SkyScenePath,
                    StringComparison.OrdinalIgnoreCase);
            });

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                Thug2Ps2LevelManifest.TryResolve(
                    resolved[0].Source, out _, cancelled.Token));
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void CorpusDatapWad_RelevantPayloadsAreByteIdenticalToTheLooseTree()
    {
        var buildRoot = FindBuildRoot();
        Assert.SkipWhen(buildRoot == null, "THUG2 PS2 final build is not available");
        var wadPath = Path.Combine(buildRoot, "DATAP.WAD");
        Assert.SkipWhen(!File.Exists(wadPath), "THUG2 PS2 DATAP.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var relevant = backend.Entries
                .Where(static entry =>
                    IsDirectLevelAsset(entry.FullName, ".geom.ps2")
                    || IsDirectLevelAsset(entry.FullName, ".tex.ps2")
                    || IsDirectLevelAsset(entry.FullName, ".col.ps2")
                    || NormalizeArchivePath(entry.FullName).Equals(
                        "scripts/game/levels.qb", StringComparison.OrdinalIgnoreCase)
                    || NormalizeArchivePath(entry.FullName).Equals(
                        "scripts/game/menu/gamemenu_levelselect.qb",
                        StringComparison.OrdinalIgnoreCase))
                .OrderBy(static entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(272, relevant.Length);

            long byteCount = 0;
            foreach (var entry in relevant)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var relativePath = NormalizeArchivePath(entry.FullName);
                var loosePath = Path.Combine(
                    buildRoot, "DATAP", relativePath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(loosePath), $"Missing loose twin: {relativePath}");
                var archiveBytes = backend.ReadEntryBytes(entry);
                var looseBytes = File.ReadAllBytes(loosePath);
                Assert.Equal(looseBytes, archiveBytes);
                byteCount += archiveBytes.Length;
            }

            Assert.Equal(170_990_469, byteCount);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void CorpusPreMirrorAndNonShippingDefinitionsRemainNonOwners()
    {
        var manifests = FindShippingManifests();
        Assert.SkipWhen(manifests == null, "THUG2 PS2 shipping manifests are not available");
        var dataRoot = GetDataRoot(manifests.Levels);
        var mirror = Path.Combine(
            dataRoot, "pre", "qb_scripts", "scripts", "game", "Levels.qb");
        Assert.True(File.Exists(mirror));
        Assert.Equal(File.ReadAllBytes(manifests.Levels), File.ReadAllBytes(mirror));

        var levelsRoot = GetLevelsRoot(manifests.Levels);
        foreach (var nonOwner in new[]
                 {
                     Path.Combine(levelsRoot, "default_sky", "default_sky.geom.ps2"),
                     Path.Combine(levelsRoot, "mainmenu", "mainmenu.geom.ps2"),
                     Path.Combine(levelsRoot, "sk5ed", "sk5ed.geom.ps2"),
                     Path.Combine(levelsRoot, "testlevel", "testlevel.geom.ps2"),
                     Path.Combine(levelsRoot, "tr_sky", "tr_sky_net.geom.ps2")
                 })
        {
            Assert.True(File.Exists(nonOwner));
            Assert.True(Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(nonOwner));
            Assert.False(Thug2Ps2LevelManifest.TryResolve(
                nonOwner, out _, TestContext.Current.CancellationToken));
        }
    }

    private string? FindBuildRoot()
    {
        if (paths.SampleBuildsDir == null)
        {
            return null;
        }

        var root = Path.Combine(paths.SampleBuildsDir, Build);
        return Directory.Exists(root) ? root : null;
    }

    private static bool IsDirectLevelAsset(string path, string suffix)
    {
        var parts = NormalizeArchivePath(path)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[1].Length > 0
               && parts[2].Length > suffix.Length
               && parts[2].EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchivePath(string path)
    {
        return path.Replace('\\', '/').Trim('/');
    }

    private ManifestPaths? FindShippingManifests()
    {
        var levels = paths.FindSampleFiles(Build, LevelsManifestName)
            .Where(static path => path.Replace('\\', '/').EndsWith(
                "/DATAP/scripts/game/levels.qb",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        var menu = paths.FindSampleFiles(Build, MenuManifestName)
            .Where(static path => path.Replace('\\', '/').EndsWith(
                "/DATAP/scripts/game/menu/gamemenu_levelselect.qb",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return levels.Length == 1 && menu.Length == 1
            ? new ManifestPaths(levels[0], menu[0])
            : null;
    }

    private static string GetLevelsRoot(string levelsManifest)
    {
        return Path.Combine(GetDataRoot(levelsManifest), "levels");
    }

    private static string GetDataRoot(string levelsManifest)
    {
        return Directory.GetParent(Directory.GetParent(
            Directory.GetParent(levelsManifest)!.FullName)!.FullName)!.FullName;
    }

    private static QbFile BuildMenu(
        bool duplicateShippingLoader = false,
        bool omitDeveloperMarker = false,
        bool markShippingAsDeveloper = false,
        bool useUnknownDynamicLoader = false)
    {
        var tokens = new List<QbToken>();
        var names = new Dictionary<uint, string>();

        uint Key(string name)
        {
            var key = QbChecksum.HashLower(name);
            names[key] = name;
            return key;
        }

        QbToken Name(string name)
        {
            return new QbToken
            {
                Type = QbTokenType.Name,
                NameChecksum = Key(name)
            };
        }

        static QbToken Token(QbTokenType type)
        {
            return new QbToken { Type = type };
        }

        var loaders = ShippingLevels.Select(static level => "Load_" + level)
            .Concat(["Load_Default", "Load_TestLevel", "load_sk5ed_gameplay"])
            .ToArray();
        if (duplicateShippingLoader)
        {
            loaders[1] = loaders[0];
        }

        if (useUnknownDynamicLoader)
        {
            loaders[^1] = "load_not_shipping";
        }

        tokens.Add(Name("level_select_menu_level_info"));
        tokens.Add(Token(QbTokenType.Equals));
        tokens.Add(Token(QbTokenType.StartArray));
        tokens.Add(Token(QbTokenType.EndOfLine));
        foreach (var loader in loaders)
        {
            tokens.Add(Token(QbTokenType.StartStruct));
            tokens.Add(Name("level"));
            tokens.Add(Token(QbTokenType.Equals));
            tokens.Add(Name(loader));
            var developer = loader is "Load_Default" or "Load_TestLevel";
            if ((developer && !omitDeveloperMarker)
                || (markShippingAsDeveloper && loader == "Load_TR"))
            {
                tokens.Add(Name("DEVKIT_ONLY"));
            }

            tokens.Add(Token(QbTokenType.EndStruct));
            tokens.Add(Token(QbTokenType.EndOfLine));
        }

        tokens.Add(Token(QbTokenType.EndArray));
        tokens.Add(Token(QbTokenType.EndOfLine));
        var itemEnd = tokens.Count;
        tokens.Add(Token(QbTokenType.EndOfFile));
        return new QbFile
        {
            FileName = MenuManifestName,
            Tokens = tokens,
            LocalNames = names,
            Items =
            [
                new QbItem
                {
                    Kind = QbItemKind.Global,
                    NameChecksum = Key("level_select_menu_level_info"),
                    Name = "level_select_menu_level_info",
                    StartTokenIndex = 0,
                    EndTokenIndex = itemEnd
                }
            ]
        };
    }

    private sealed record ManifestPaths(string Levels, string Menu);
}
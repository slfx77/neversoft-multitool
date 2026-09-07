using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class ThugPs2LevelManifestTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";
    private static readonly string[] ExpectedArchiveOwners =
    [
        "NJ", "NY", "FL", "SD", "HI", "VC", "SJ", "RU", "SE",
        "TestLevel", "SC", "DJ", "PH", "VN", "HN", "SC2",
        "mainmenu", "cas_bedroom", "nj_skateshop"
    ];

    [Fact]
    public void TryParse_RequiresExactGenericLoaderAndPerEntryWrapper()
    {
        var valid = BuildManifest([
            new Definition("Level_NJ", "Load_NJ", "NJ", "NJ_Sky", null)
        ]);

        Assert.True(ThugPs2LevelManifest.TryParse(
            valid,
            out var entries,
            out var editorAlternatives,
            TestContext.Current.CancellationToken));
        var entry = Assert.Single(entries);
        Assert.Equal("Level_NJ", entry.StructureName);
        Assert.Equal("Load_NJ", entry.LoadScriptName);
        Assert.Equal("NJ", entry.LevelName);
        Assert.Equal("NJ_Sky", entry.SkyName);
        Assert.Null(entry.OuterShellName);
        Assert.Empty(editorAlternatives);

        var wrongWrapper = BuildManifest([
            new Definition("Level_NJ", "Load_NJ", "NJ", "NJ_Sky", null)
        ], wrongWrapperTarget: "Level_NY");
        Assert.False(ThugPs2LevelManifest.TryParse(
            wrongWrapper,
            out entries,
            out editorAlternatives,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);
        Assert.Empty(editorAlternatives);

        var networkSky = BuildManifest([
            new Definition("Level_NJ", "Load_NJ", "NJ", "NJ_Sky", null)
        ], putIsNetOnSky: true);
        Assert.False(ThugPs2LevelManifest.TryParse(
            networkSky,
            out entries,
            out editorAlternatives,
            TestContext.Current.CancellationToken));
        Assert.Empty(entries);
        Assert.Empty(editorAlternatives);
    }

    [Fact]
    public void TryParse_RetainsDuplicateDirectOwnerForSelectedSceneRejection()
    {
        var qb = BuildManifest([
            new Definition("Level_First", "Load_First", "same", "first_Sky", null),
            new Definition("Level_Second", "Load_Second", "same", "second_Sky", null)
        ]);

        Assert.True(ThugPs2LevelManifest.TryParse(
            qb,
            out var entries,
            out var editorAlternatives,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, entries.Count);
        Assert.All(entries, static entry => Assert.Equal("same", entry.LevelName));
        Assert.Empty(editorAlternatives);
    }

    [Fact]
    public void TryParse_EditorDefaultsProduceAlternativesButNeverDirectOwners()
    {
        var qb = BuildManifest(
            [new Definition("Level_NJ", "Load_NJ", "NJ", "NJ_Sky", null)],
            [
                new EditorDefinition("Level_Sk5Ed", "sk5ed_Sky", "sk5ed_shell"),
                new EditorDefinition("Level_Sk5Ed2", "sk5ed2_Sky", "sk5ed2_shell")
            ]);

        Assert.True(ThugPs2LevelManifest.TryParse(
            qb,
            out var entries,
            out var editorAlternatives,
            TestContext.Current.CancellationToken));
        Assert.Single(entries);
        Assert.Equal(2, editorAlternatives.Count);
        Assert.All(editorAlternatives, static entry =>
        {
            Assert.Equal("sk5ed", entry.LevelName);
            Assert.Equal("Load_Sk5Ed", entry.LoadScriptName);
        });
        Assert.Equal(
            ["sk5ed_shell", "sk5ed2_shell"],
            editorAlternatives.Select(static entry => entry.OuterShellName).ToArray());
    }

    [Fact]
    public void OwnerSelector_MissingDuplicateAndCancellationFailClosed()
    {
        var first = Path.Combine("build", "Levels", "NJ");
        var duplicate = Path.Combine("build", "Levels", "nj");

        Assert.Null(ThugPs2LevelManifest.SelectUniqueOwnedPath(
            [], "NJ", TestContext.Current.CancellationToken));
        Assert.Equal(first,
            ThugPs2LevelManifest.SelectUniqueOwnedPath(
                [first], "nj", TestContext.Current.CancellationToken));
        Assert.Null(ThugPs2LevelManifest.SelectUniqueOwnedPath(
            [first, duplicate], "NJ", TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ThugPs2LevelManifest.SelectUniqueOwnedPath(
                [first], "NJ", cancelled.Token));
    }

    [Fact]
    public void RawArchivePackageSelection_PathNamesAreExactAndCaseFoldDuplicatesFailClosed()
    {
        byte[] expected = [1, 2, 3, 4];
        var uniquePre = BuildPlainPre(
            (@"levels\NJ\NJ.tex.ps2", expected));
        var duplicateEntryPre = BuildPlainPre(
            (@"levels\NJ\NJ.tex.ps2", expected),
            ("LEVELS/nj/nj.TEX.PS2", expected));

        WithSyntheticArchive(
            [
                (@"levels\NJ\NJ.geom.ps2", new byte[] { 0 }),
                (@"pre\NJscn.pre", uniquePre)
            ],
            composition =>
            {
                var actual = ThugPs2LevelManifest.ReadRawPackagedTexture(
                    composition,
                    "NJ",
                    isNetworkAsset: false,
                    out var selectedName,
                    TestContext.Current.CancellationToken);
                Assert.Equal(expected, actual);
                Assert.Equal(
                    "pre/NJscn.pre::levels/NJ/NJ.tex.ps2",
                    NormalizeArchivePath(selectedName!),
                    ignoreCase: true);
            });

        WithSyntheticArchive(
            [
                (@"levels\NJ\NJ.geom.ps2", new byte[] { 0 }),
                (@"pre\NJscn.pre", uniquePre),
                ("PRE/njSCN.PRE", uniquePre)
            ],
            composition => Assert.Throws<InvalidDataException>(() =>
                ThugPs2LevelManifest.ReadRawPackagedTexture(
                    composition,
                    "NJ",
                    isNetworkAsset: false,
                    out _,
                    TestContext.Current.CancellationToken)));

        WithSyntheticArchive(
            [
                (@"levels\NJ\NJ.geom.ps2", new byte[] { 0 }),
                (@"pre\NJscn.pre", duplicateEntryPre)
            ],
            composition => Assert.Throws<InvalidDataException>(() =>
                ThugPs2LevelManifest.ReadRawPackagedTexture(
                    composition,
                    "NJ",
                    isNetworkAsset: false,
                    out _,
                    TestContext.Current.CancellationToken)));

        WithSyntheticArchive(
            [
                (@"levels\NJ\NJ.geom.ps2", new byte[] { 0 }),
                (@"pre\NJscn_NET.pre", uniquePre)
            ],
            composition =>
            {
                Assert.Null(ThugPs2LevelManifest.ReadRawPackagedTexture(
                    composition,
                    "NJ",
                    isNetworkAsset: false,
                    out var selectedName,
                    TestContext.Current.CancellationToken));
                Assert.Null(selectedName);
            });
    }

    [CorpusFact]
    public void CorpusManifest_HasExactEnvelopeMapAndFiveAmbiguousEditorThemes()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var bytes = File.ReadAllBytes(manifest!);
        Assert.Equal(ThugPs2LevelManifest.ShippingManifestLength, bytes.Length);
        Assert.Equal(
            "A03F65BD1912D35A13215ACFF9270961DE0404FF6233CCE495F8547AF78CE7E9",
            Convert.ToHexString(SHA256.HashData(bytes)));

        var qb = QbFile.Parse(bytes, Path.GetFileName(manifest));
        Assert.Equal(38, qb.ScriptCount);
        Assert.Equal(124, qb.GlobalCount);
        Assert.True(ThugPs2LevelManifest.TryParse(
            qb,
            out var entries,
            out var editorAlternatives,
            TestContext.Current.CancellationToken));

        var actual = entries
            .Select(static entry => Map(
                entry.StructureName,
                entry.LevelName,
                entry.SkyName,
                entry.OuterShellName))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expected = new[]
        {
            Map("Level_Default", "Default", "Default_Sky", null),
            Map("Level_EmptyDefault", "Default", "NJ_Sky", null),
            Map("Level_NJ", "NJ", "NJ_Sky", null),
            Map("Level_NY", "NY", "NY_Sky", null),
            Map("Level_FL", "FL", "FL_Sky", null),
            Map("Level_SD", "SD", "SD_Sky", null),
            Map("Level_HI", "HI", "HI_Sky", null),
            Map("Level_VC", "VC", "VC_Sky", null),
            Map("Level_SJ", "SJ", null, null),
            Map("Level_RU", "RU", "RU_Sky", null),
            Map("Level_AU", "AU", "AU_Sky", null),
            Map("Level_SE", "SE", "SE_Sky", null),
            Map("Level_TestLevel", "TestLevel", "Green_Sky", null),
            Map("Level_SC", "SC", "SC_Sky", null),
            Map("Level_DJ", "DJ", "DJ_Sky", null),
            Map("Level_PH", "PH", "PH_Sky", null),
            Map("Level_VN", "VN", "vn_Sky", null),
            Map("Level_HN", "HN", "HN_Sky", null),
            Map("Level_SC2", "SC2", "sc2_Sky", null),
            Map("Level_WWW", "WWW", "WWW_Sky", null),
            Map("Level_Test", "Test", "NY_Sky", null),
            Map("level_Mainmenu", "mainmenu", null, null),
            Map("level_cas", "cas_bedroom", "CAS_bedroom_Sky", null),
            Map("level_boardshop", "nj_skateshop", null, null)
        }.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, actual);

        var actualEditors = editorAlternatives
            .Select(static entry => Map(
                entry.StructureName,
                entry.LevelName,
                entry.SkyName,
                entry.OuterShellName))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedEditors = new[]
        {
            Map("Level_Sk5Ed", "sk5ed", "sk5ed_Sky", "sk5ed_shell"),
            Map("Level_Sk5Ed2", "sk5ed", "sk5ed2_Sky", "sk5ed2_shell"),
            Map("Level_Sk5Ed3", "sk5ed", "sk5ed3_Sky", "sk5ed3_shell"),
            Map("Level_Sk5Ed4", "sk5ed", "sk5ed4_Sky", "sk5ed4_shell"),
            Map("Level_Sk5Ed5", "sk5ed", "sk5ed5_Sky", "sk5ed5_shell")
        }.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expectedEditors, actualEditors);
    }

    [CorpusFact]
    public void CorpusLooseScenes_ResolveExactlyThirtyEightDirectMainVariants()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest!);
        var scenes = FindScenes(levelsRoot);
        var resolved = scenes
            .Select(path => (
                Path: path,
                Success: ThugPs2LevelManifest.TryResolve(
                    path, out var ownership, TestContext.Current.CancellationToken),
                Ownership: ownership))
            .Where(static candidate => candidate.Success)
            .ToArray();

        Assert.Equal(121, scenes.Length);
        Assert.Equal(38, resolved.Length);
        Assert.Equal(19, resolved.Count(static candidate =>
            candidate.Ownership!.IsNetworkVariant));
        Assert.Equal(19, resolved.Count(static candidate =>
            !candidate.Ownership!.IsNetworkVariant));
        Assert.Equal(32, resolved.Count(static candidate =>
            candidate.Ownership!.SkyScenePath != null));
        Assert.Equal(6, resolved.Count(static candidate =>
            candidate.Ownership!.SkyScenePath == null));
        Assert.All(resolved, static candidate =>
            Assert.Null(candidate.Ownership!.OuterShellScenePath));

        var expectedOwners = ExpectedArchiveOwners
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var actualOwners = resolved
            .Select(static candidate => candidate.Ownership!.ManifestEntry.LevelName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(expectedOwners, actualOwners);

        long composedTriangles = 0;
        foreach (var candidate in resolved)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            composedTriangles += CountStandaloneTriangles(candidate.Path);
            if (candidate.Ownership!.SkyScenePath != null)
                composedTriangles += CountStandaloneTriangles(candidate.Ownership.SkyScenePath);
        }
        Assert.Equal(1_481_704, composedTriangles);
    }

    [CorpusFact]
    public void CorpusLooseScenes_ResolveExactPreOwnedTextureDictionaries()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest!);
        var skate5Root = Directory.GetParent(levelsRoot)!.FullName;
        var resolved = FindScenes(levelsRoot)
            .Select(path => (
                Path: path,
                Success: ThugPs2LevelManifest.TryResolve(
                    path, out var ownership, TestContext.Current.CancellationToken),
                Ownership: ownership))
            .Where(static candidate => candidate.Success)
            .ToArray();

        var mainOwners = new[]
        {
            "NJ", "NY", "FL", "SD", "HI", "VC", "SJ", "RU", "SE",
            "TestLevel", "SC", "DJ", "PH", "VN", "HN", "SC2",
            "mainmenu", "cas_bedroom", "nj_skateshop"
        };
        var expectedMainTextures = mainOwners
            .SelectMany(static owner => new[]
            {
                PackagedTexture(owner, false, owner, false),
                PackagedTexture(owner, true, owner, true)
            })
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(38, resolved.Length);
        Assert.Equal(38, resolved.Count(static candidate =>
            candidate.Ownership!.LevelTexturePath != null));
        var actualMainTextures = resolved
            .Select(candidate => RelativeTexturePath(
                skate5Root, candidate.Ownership!.LevelTexturePath!))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedMainTextures, actualMainTextures);

        var skyOwners = new[]
        {
            (Level: "NJ", Sky: "NJ_Sky"),
            (Level: "NY", Sky: "NY_Sky"),
            (Level: "FL", Sky: "FL_Sky"),
            (Level: "SD", Sky: "SD_Sky"),
            (Level: "HI", Sky: "HI_Sky"),
            (Level: "VC", Sky: "VC_Sky"),
            (Level: "RU", Sky: "RU_Sky"),
            (Level: "SE", Sky: "SE_Sky"),
            (Level: "SC", Sky: "SC_Sky"),
            (Level: "DJ", Sky: "DJ_Sky"),
            (Level: "PH", Sky: "PH_Sky"),
            (Level: "VN", Sky: "vn_Sky"),
            (Level: "HN", Sky: "HN_Sky"),
            (Level: "SC2", Sky: "sc2_Sky"),
            (Level: "cas_bedroom", Sky: "CAS_bedroom_Sky")
        };
        var expectedSkyTextures = skyOwners
            .SelectMany(static owner => new[]
            {
                PackagedTexture(owner.Level, false, owner.Sky, false),
                PackagedTexture(owner.Level, true, owner.Sky, false)
            })
            .Order(StringComparer.Ordinal)
            .ToArray();
        var actualSkyTextures = resolved
            .Where(static candidate => candidate.Ownership!.SkyTexturePath != null)
            .Select(candidate => RelativeTexturePath(
                skate5Root, candidate.Ownership!.SkyTexturePath!))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(30, actualSkyTextures.Length);
        Assert.Equal(expectedSkyTextures, actualSkyTextures);
        Assert.All(resolved, candidate =>
        {
            var ownership = candidate.Ownership!;
            var level = ownership.ManifestEntry.LevelName;
            Assert.Equal(
                PackagedTexture(
                    level,
                    ownership.IsNetworkVariant,
                    level,
                    ownership.IsNetworkVariant),
                RelativeTexturePath(skate5Root, ownership.LevelTexturePath!));
            Assert.Null(ownership.OuterShellTexturePath);

            if (level.Equals("TestLevel", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal("Green_Sky", ownership.ManifestEntry.SkyName, ignoreCase: true);
                Assert.Null(ownership.SkyTexturePath);
                return;
            }

            var sky = ownership.ManifestEntry.SkyName;
            if (sky == null)
            {
                Assert.Null(ownership.SkyTexturePath);
                return;
            }

            Assert.NotNull(ownership.SkyTexturePath);
            Assert.Equal(
                PackagedTexture(
                    level,
                    ownership.IsNetworkVariant,
                    sky,
                    false),
                RelativeTexturePath(skate5Root, ownership.SkyTexturePath!));
        });

        var intentionallyUntextured = resolved
            .Where(static candidate =>
                candidate.Ownership!.ManifestEntry.SkyName != null
                && candidate.Ownership.SkyTexturePath == null)
            .ToArray();
        Assert.Equal(2, intentionallyUntextured.Length);
        Assert.All(intentionallyUntextured, static candidate =>
        {
            Assert.Equal(
                "TestLevel",
                candidate.Ownership!.ManifestEntry.LevelName,
                ignoreCase: true);
            Assert.Equal(
                "Green_Sky",
                candidate.Ownership.ManifestEntry.SkyName,
                ignoreCase: true);
        });

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ThugPs2LevelManifest.TryResolve(
                resolved[0].Path, out _, cancelled.Token));
    }

    [CorpusFact]
    public void CorpusSkate5Wad_ResolvesThirtyEightOwnersAndExactRawPreDictionaries()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest!);
        var wadPath = Path.Combine(GetBuildRoot(manifest!), "SKATE5.WAD");
        Assert.SkipWhen(!File.Exists(wadPath), "THUG PS2 SKATE5.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            Assert.Equal(9_591, backend!.Entries.Count);
            Assert.Equal(
                backend.Entries.Count,
                backend.Entries.Select(static entry => NormalizeArchivePath(entry.FullName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());

            var scenes = backend.Entries
                .Where(static entry => IsDirectLevelScene(entry.FullName))
                .ToArray();
            Assert.Equal(121, scenes.Length);
            var resolved = scenes.Select(entry =>
                {
                    var source = new ArchiveAssetSource(backend, entry);
                    var success = ThugPs2LevelManifest.TryResolve(
                        source,
                        out var ownership,
                        TestContext.Current.CancellationToken);
                    return (Source: source, Success: success, Ownership: ownership);
                })
                .Where(static candidate => candidate.Success)
                .ToArray();
            Assert.Equal(38, resolved.Length);
            Assert.Equal(19, resolved.Count(static candidate =>
                candidate.Ownership!.IsNetworkVariant));

            var relevantPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "scripts/game/levels.qb"
            };
            foreach (var candidate in resolved)
            {
                var ownership = candidate.Ownership!;
                relevantPaths.Add(NormalizeArchivePath(ownership.LevelScenePath));
                if (ownership.SkyScenePath != null)
                    relevantPaths.Add(NormalizeArchivePath(ownership.SkyScenePath));
                var owner = ownership.ManifestEntry.LevelName;
                var net = ownership.IsNetworkVariant ? "_NET" : string.Empty;
                relevantPaths.Add($"pre/{owner}scn{net}.pre");
                relevantPaths.Add($"pre/{owner}col{net}.pre");
            }
            Assert.Equal(131, relevantPaths.Count);

            var skate5Root = Directory.GetParent(levelsRoot)!.FullName;
            var looseFiles = Directory.EnumerateFiles(
                    skate5Root, "*", SearchOption.AllDirectories)
                .ToDictionary(
                    path => NormalizeArchivePath(Path.GetRelativePath(skate5Root, path)),
                    StringComparer.OrdinalIgnoreCase);
            long relevantBytes = 0;
            foreach (var relativePath in relevantPaths)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var archiveEntry = Assert.Single(backend.Entries.Where(entry =>
                    NormalizeArchivePath(entry.FullName).Equals(
                        relativePath, StringComparison.OrdinalIgnoreCase)));
                Assert.True(looseFiles.TryGetValue(relativePath, out var loosePath));
                var archiveBytes = backend.ReadEntryBytes(archiveEntry);
                Assert.Equal(File.ReadAllBytes(loosePath!), archiveBytes);
                relevantBytes += archiveBytes.Length;
            }
            Assert.Equal(148_108_989, relevantBytes);

            var dictionaries = 0;
            long dictionaryBytes = 0;
            foreach (var candidate in resolved)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var ownership = candidate.Ownership!;
                var mainSource = Assert.IsType<ArchiveAssetSource>(ownership.LevelSource);
                Assert.Same(backend, mainSource.Backend);
                Assert.Same(candidate.Source.Entry, mainSource.Entry);
                Assert.Null(ownership.LevelTexturePath);
                Assert.Null(ownership.SkyTexturePath);

                var looseMain = Path.Combine(
                    levelsRoot,
                    ownership.ManifestEntry.LevelName,
                    ownership.ManifestEntry.LevelName
                    + (ownership.IsNetworkVariant ? "_net" : string.Empty)
                    + SceneSuffix);
                Assert.True(ThugPs2LevelManifest.TryResolve(
                    looseMain,
                    out var looseOwnership,
                    TestContext.Current.CancellationToken));

                var mainBytes = ThugPs2LevelManifest.ReadRawPackagedTexture(
                    ownership,
                    ownership.ManifestEntry.LevelName,
                    ownership.IsNetworkVariant,
                    out var mainName,
                    TestContext.Current.CancellationToken);
                Assert.NotNull(mainBytes);
                Assert.NotNull(mainName);
                Assert.NotNull(looseOwnership!.LevelTexturePath);
                Assert.Equal(File.ReadAllBytes(looseOwnership.LevelTexturePath!), mainBytes);
                dictionaries++;
                dictionaryBytes += mainBytes!.Length;

                if (ownership.ManifestEntry.SkyName is not { } skyName)
                    continue;
                var skyBytes = ThugPs2LevelManifest.ReadRawPackagedTexture(
                    ownership,
                    skyName,
                    false,
                    out _,
                    TestContext.Current.CancellationToken);
                if (skyName.Equals("Green_Sky", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Null(skyBytes);
                    Assert.Null(looseOwnership.SkyTexturePath);
                    continue;
                }

                Assert.NotNull(skyBytes);
                Assert.NotNull(looseOwnership.SkyTexturePath);
                Assert.Equal(File.ReadAllBytes(looseOwnership.SkyTexturePath!), skyBytes);
                dictionaries++;
                dictionaryBytes += skyBytes!.Length;
            }

            Assert.Equal(68, dictionaries);
            Assert.Equal(82_496_288, dictionaryBytes);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void CorpusResidueMtxAndLooseCollisionControlsStayOutsideOwnership()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest!);
        var scenes = FindScenes(levelsRoot);
        var referencedAssetNames = ReferencedAssetNames(QbFile.Parse(manifest!));
        var residue = scenes
            .Select(static path => StripNetworkSuffix(
                Path.GetFileName(path)[..^SceneSuffix.Length]))
            .Where(asset => !referencedAssetNames.Contains(asset))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(new[]
        {
            "CarTest", "Lon", "Lon_Sky", "Motox", "motox2", "pink_sky",
            "Sch", "Sch_Sky", "SJ_Sky", "SkateShop", "Skateshop_Sky",
            "SP", "SP_Sky", "Team_HQ"
        }.Order(StringComparer.OrdinalIgnoreCase), residue);

        Assert.Empty(Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".col.ps2", StringComparison.OrdinalIgnoreCase)
                                  || path.EndsWith(".col", StringComparison.OrdinalIgnoreCase)));

        var buildRoot = Directory.GetParent(
            Directory.GetParent(levelsRoot)!.FullName)!.FullName;
        var mtxLevels = Path.Combine(buildRoot, "MTX", "SKATE5", "Levels");
        var mtxScenes = Directory.EnumerateFiles(
                mtxLevels, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(4, mtxScenes.Length);
        Assert.All(mtxScenes, path =>
        {
            var stem = Path.GetFileName(path)[..^SceneSuffix.Length];
            Assert.True(File.Exists(Path.Combine(
                Path.GetDirectoryName(path)!, stem + ".col.ps2")));
            Assert.False(ThugPs2LevelManifest.TryResolve(
                path, out _, TestContext.Current.CancellationToken));
        });

        Assert.DoesNotContain(scenes, path =>
            ThugPs2LevelManifest.TryResolve(
                path, out var ownership, TestContext.Current.CancellationToken)
            && ownership!.ManifestEntry.LevelName.Equals(
                "AU", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scenes, path =>
            ThugPs2LevelManifest.TryResolve(
                path, out var ownership, TestContext.Current.CancellationToken)
            && ownership!.ManifestEntry.LevelName.Equals(
                "WWW", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scenes, path =>
            ThugPs2LevelManifest.TryResolve(
                path, out var ownership, TestContext.Current.CancellationToken)
            && ownership!.ManifestEntry.LevelName.Equals(
                "sk5ed", StringComparison.OrdinalIgnoreCase));
    }

    [CorpusFact]
    public void Corpus_AllLooseScenesParseAndSerializeStandaloneGlb()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var scenes = FindScenes(GetLevelsRoot(manifest!));
        long triangles = 0;
        foreach (var path in scenes)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var document = BuildStandaloneDocument(path);
            var (glb, exportedTriangles) = ModelExportService.BuildGlbBytes(document);
            Assert.NotNull(glb);
            Assert.Equal(document.TriangleCount, exportedTriangles);
            triangles += exportedTriangles;
        }

        Assert.Equal(121, scenes.Length);
        Assert.Equal(2_130_799, triangles);
    }

    private string? FindShippingManifest()
    {
        var candidates = paths.FindSampleFiles(Build, "Levels.qb")
            .Where(static path =>
            {
                var normalized = path.Replace('\\', '/');
                return normalized.EndsWith(
                           "/SKATE5/Scripts/game/Levels.qb",
                           StringComparison.OrdinalIgnoreCase)
                       && !normalized.Contains("/MTX/", StringComparison.OrdinalIgnoreCase);
            })
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static string GetLevelsRoot(string manifest)
    {
        var gameDirectory = Directory.GetParent(manifest)!;
        var scriptsDirectory = gameDirectory.Parent!;
        var skate5Root = scriptsDirectory.Parent!;
        return Path.Combine(skate5Root.FullName, "Levels");
    }

    private static string GetBuildRoot(string manifest) =>
        Directory.GetParent(manifest)!.Parent!.Parent!.Parent!.FullName;

    private static bool IsDirectLevelScene(string value)
    {
        var parts = NormalizeArchivePath(value)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[2].EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchivePath(string value) =>
        value.Replace('\\', '/').Trim('/');

    private static string[] FindScenes(string levelsRoot) =>
        Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static int CountStandaloneTriangles(string path) =>
        BuildStandaloneDocument(path).TriangleCount;

    private static ModelDocument BuildStandaloneDocument(string path)
    {
        var scene = Ps2GeomFile.Parse(path);
        var document = new ModelDocument
        {
            Name = Path.GetFileName(path)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom
        };
        Ps2SceneGeometryWriter.PopulatePs2Geom(document, scene, null, null);
        return document;
    }

    private static HashSet<string> ReferencedAssetNames(QbFile qb)
    {
        Assert.True(ThugPs2LevelManifest.TryParse(
            qb,
            out var entries,
            out var editorAlternatives,
            TestContext.Current.CancellationToken));
        return entries.SelectMany(static entry => new[]
            {
                entry.LevelName,
                entry.SkyName,
                entry.OuterShellName
            })
            .Concat(editorAlternatives.SelectMany(static entry => new[]
            {
                entry.LevelName,
                entry.SkyName,
                entry.OuterShellName
            }))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string StripNetworkSuffix(string stem) =>
        stem.EndsWith("_net", StringComparison.OrdinalIgnoreCase)
            ? stem[..^4]
            : stem;

    private static string PackagedTexture(
        string owner,
        bool networkPackage,
        string asset,
        bool networkTexture) =>
        ($"Pre/{owner}scn{(networkPackage ? "_NET" : string.Empty)}"
         + $"/Levels/{asset}/{asset}{(networkTexture ? "_net" : string.Empty)}.tex.ps2")
            .ToLowerInvariant();

    private static string RelativeTexturePath(string skate5Root, string texturePath) =>
        Path.GetRelativePath(skate5Root, texturePath)
            .Replace('\\', '/')
            .ToLowerInvariant();

    private static string Map(
        string structure,
        string level,
        string? sky,
        string? shell) =>
        $"{structure}|{level}|{sky ?? "-"}|{shell ?? "-"}";

    private static void WithSyntheticArchive(
        IReadOnlyList<(string Name, byte[] Data)> entries,
        Action<ThugPs2LevelManifest.Resolved> assertion)
    {
        var tempDirectory = Directory.CreateTempSubdirectory(
            "nmt-thug-ps2-package-").FullName;
        ArchiveAssetBackend? backend = null;
        try
        {
            var wadPath = Path.Combine(tempDirectory, "SKATE5.WAD");
            using (var wad = new MemoryStream())
            using (var hed = new MemoryStream())
            using (var writer = new BinaryWriter(hed, Encoding.ASCII, leaveOpen: true))
            {
                foreach (var (name, data) in entries)
                {
                    var offset = checked((uint)wad.Length);
                    wad.Write(data);
                    writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
                    writer.Write(new byte[(4 - hed.Length % 4) % 4]);
                    writer.Write(offset);
                    writer.Write(checked((uint)data.Length));
                }

                writer.Write((byte)0xFF);
                writer.Flush();
                File.WriteAllBytes(wadPath, wad.ToArray());
                File.WriteAllBytes(
                    Path.Combine(tempDirectory, "SKATE5.HED"),
                    hed.ToArray());
            }

            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var mainEntry = Assert.Single(backend!.Entries.Where(static entry =>
                NormalizeArchivePath(entry.FullName).Equals(
                    "levels/NJ/NJ.geom.ps2",
                    StringComparison.OrdinalIgnoreCase)));
            Assert.Empty(mainEntry.Directory);
            Assert.Contains('\\', mainEntry.Name);
            var mainSource = new ArchiveAssetSource(backend, mainEntry);
            Assert.True(ThugPs2LevelManifest.IsCanonicalSceneCandidate(
                mainSource,
                TestContext.Current.CancellationToken));
            var manifestEntry = new ThugPs2LevelManifest.Entry(
                StructureChecksum: 1,
                StructureName: "Level_NJ",
                LoadScriptChecksum: 2,
                LoadScriptName: "Load_NJ",
                LevelName: "NJ",
                SkyName: null,
                OuterShellName: null);
            assertion(new ThugPs2LevelManifest.Resolved(
                manifestEntry,
                ManifestPath: "scripts/game/levels.qb",
                LevelScenePath: "levels/NJ/NJ.geom.ps2",
                SkyScenePath: null,
                OuterShellScenePath: null,
                LevelTexturePath: null,
                SkyTexturePath: null,
                OuterShellTexturePath: null,
                IsNetworkVariant: false,
                LevelSource: mainSource,
                SkySource: null,
                OuterShellSource: null));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            try
            {
                if (Directory.Exists(tempDirectory))
                    Directory.Delete(tempDirectory, recursive: true);
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }

    private static byte[] BuildPlainPre(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(checked((uint)entries.Length));
        foreach (var (name, data) in entries)
        {
            writer.Write(new byte[(4 - stream.Length % 4) % 4]);
            writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
            writer.Write(new byte[(4 - stream.Length % 4) % 4]);
            writer.Write(checked((uint)data.Length));
            writer.Write(data);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static QbFile BuildManifest(
        IReadOnlyList<Definition> definitions,
        IReadOnlyList<EditorDefinition>? editors = null,
        string? wrongWrapperTarget = null,
        bool putIsNetOnSky = false)
    {
        var tokens = new List<QbToken>();
        var items = new List<QbItem>();
        var localNames = new Dictionary<uint, string>();

        uint Key(string name)
        {
            var checksum = QbChecksum.HashLower(name);
            localNames[checksum] = name;
            return checksum;
        }

        QbToken Name(string name) => new()
        {
            Type = QbTokenType.Name,
            NameChecksum = Key(name)
        };

        static QbToken Token(QbTokenType type) => new() { Type = type };

        void AddLine(params QbToken[] line)
        {
            tokens.AddRange(line);
            tokens.Add(Token(QbTokenType.EndOfLine));
        }

        void AddSceneCall(string command, string value, params string[] flags)
        {
            var line = new List<QbToken>
            {
                Name(command),
                Name("scene"),
                Token(QbTokenType.Equals),
                Token(QbTokenType.Arg),
                Name(value)
            };
            line.AddRange(flags.Select(Name));
            AddLine(line.ToArray());
        }

        void AddScript(string name, Action body)
        {
            var start = tokens.Count;
            AddLine(Token(QbTokenType.KeywordScript), Name(name));
            body();
            AddLine(Token(QbTokenType.KeywordEndScript));
            items.Add(new QbItem
            {
                Kind = QbItemKind.Script,
                NameChecksum = Key(name),
                Name = name,
                StartTokenIndex = start,
                EndTokenIndex = tokens.Count
            });
        }

        void AddNameField(string field, string value) =>
            AddLine(Name(field), Token(QbTokenType.Equals), Name(value));

        void AddStringField(string field, string value) =>
            AddLine(Name(field), Token(QbTokenType.Equals), new QbToken
            {
                Type = QbTokenType.String,
                StringValue = value
            });

        AddScript("load_level", () =>
        {
            AddLine(Name("park_editor"));
            AddSceneCall("LoadScene", "sky", putIsNetOnSky ? ["is_net"] : []);
            AddSceneCall("LoadScene", "level", "is_dictionary");
            AddSceneCall("LoadScene", "outer_shell", "no_supersectors");
            AddSceneCall("LoadScene", "level", "is_net");
            AddSceneCall("LoadScene", "level");
            AddSceneCall("LoadCollision", "level");
            AddSceneCall("LoadCollision", "level", "is_net");
            AddSceneCall("LoadCollision", "level");
            AddSceneCall("LoadCollision", "outer_shell");
        });

        foreach (var definition in definitions)
        {
            AddScript(definition.LoadScript, () =>
                AddLine(Name("load_level"), Name(
                    wrongWrapperTarget ?? definition.Structure)));
        }

        if (editors is { Count: > 0 })
        {
            AddLine(Name("Level_sk5ed_defaults"), Token(QbTokenType.Equals));
            AddLine(Token(QbTokenType.StartStruct));
            AddLine(Name("park_editor"));
            AddNameField("load_script", "Load_Sk5Ed");
            AddStringField("level", "sk5ed");
            AddLine(Token(QbTokenType.EndStruct));
        }

        foreach (var definition in definitions)
        {
            AddLine(Name(definition.Structure), Token(QbTokenType.Equals),
                Token(QbTokenType.StartStruct));
            AddNameField("structure_name", definition.Structure);
            AddNameField("load_script", definition.LoadScript);
            AddStringField("level", definition.Level);
            if (definition.Sky != null)
                AddStringField("sky", definition.Sky);
            if (definition.Shell != null)
                AddStringField("outer_shell", definition.Shell);
            AddLine(Token(QbTokenType.EndStruct));
        }

        if (editors != null)
        {
            foreach (var editor in editors)
            {
                AddLine(Name(editor.Structure), Token(QbTokenType.Equals),
                    Token(QbTokenType.StartStruct));
                AddLine(Name("Level_sk5ed_defaults"));
                AddNameField("structure_name", editor.Structure);
                AddStringField("sky", editor.Sky);
                AddStringField("outer_shell", editor.Shell);
                AddLine(Token(QbTokenType.EndStruct));
            }
        }

        tokens.Add(Token(QbTokenType.EndOfFile));
        return new QbFile
        {
            FileName = "Levels.qb",
            Tokens = tokens,
            Items = items,
            LocalNames = localNames
        };
    }

    private sealed record Definition(
        string Structure,
        string LoadScript,
        string Level,
        string? Sky,
        string? Shell);

    private sealed record EditorDefinition(
        string Structure,
        string Sky,
        string Shell);
}

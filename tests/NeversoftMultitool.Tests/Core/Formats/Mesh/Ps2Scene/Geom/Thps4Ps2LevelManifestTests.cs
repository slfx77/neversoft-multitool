using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Thps4Ps2LevelManifestTests(TestPaths paths)
{
    private const string Ps2Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private const string PcBuild = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";

    [Fact]
    public void TryParse_ReusesAuthoredMotoxSkyAndEditorShellGrammar()
    {
        var qb = BuildManifest(
            ("Level_Motox", "motox", "hof_Sky", null),
            ("Level_Sk4Ed", "sk4ed", "sk4ed_Sky", "sk4ed_shell"));

        Assert.True(Thps4Ps2LevelManifest.TryParse(qb, out var entries));
        Assert.Equal(2, entries.Count);
        Assert.Equal("hof_Sky", entries["motox"].SkyName);
        Assert.Null(entries["motox"].OuterShellName);
        Assert.Equal("sk4ed_Sky", entries["sk4ed"].SkyName);
        Assert.Equal("sk4ed_shell", entries["sk4ed"].OuterShellName);
    }

    [Fact]
    public void TryParse_DuplicateStructureOwnershipFailsClosed()
    {
        var qb = BuildManifest(
            ("Level_Duplicate", "first", "first_Sky", null),
            ("Level_Duplicate", "second", "second_Sky", null));

        Assert.False(Thps4Ps2LevelManifest.TryParse(qb, out var entries));
        Assert.Empty(entries);
    }

    [Fact]
    public void OptionalOwnerSelector_MissingAndCaseVariantDuplicatesFailClosed()
    {
        var first = Path.Combine("build", "Levels", "Hof_Sky");
        var duplicate = Path.Combine("build", "Levels", "hof_sky");

        Assert.Null(Thps4Ps2LevelManifest.SelectUniqueOwnedPath([], "Hof_Sky", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(first,
            Thps4Ps2LevelManifest.SelectUniqueOwnedPath([first], "hof_sky", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(Thps4Ps2LevelManifest.SelectUniqueOwnedPath(
            [first, duplicate], "Hof_Sky", cancellationToken: TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void CorpusLevelsQb_MatchesTheProvenPcOwnershipMapExactly()
    {
        var ps2Manifest = FindShippingManifest(Ps2Build, "/SKATE4/Scripts/Levels.qb");
        var pcManifest = FindShippingManifest(PcBuild, "/data/scripts/Levels.qb");
        Assert.SkipWhen(ps2Manifest == null || pcManifest == null,
            "THPS4 PS2 and PC shipping Levels.qb files are not both available");

        Assert.True(Thps4Ps2LevelManifest.TryParse(
            QbFile.Parse(ps2Manifest), out var ps2Entries));
        Assert.True(Thps4PcLevelManifest.TryParse(
            QbFile.Parse(pcManifest), out var pcEntries));
        Assert.Equal(13, ps2Entries.Count);
        Assert.Equal(13, pcEntries.Count);

        var ps2Map = ps2Entries.Values
            .Select(static entry => (
                Structure: entry.StructureName.ToLowerInvariant(),
                Level: entry.LevelName.ToLowerInvariant(),
                Sky: entry.SkyName?.ToLowerInvariant(),
                Shell: entry.OuterShellName?.ToLowerInvariant()))
            .OrderBy(static entry => entry.Level, StringComparer.Ordinal)
            .ToArray();
        var pcMap = pcEntries.Values
            .Select(static entry => (
                Structure: entry.StructureName.ToLowerInvariant(),
                Level: entry.LevelName.ToLowerInvariant(),
                Sky: entry.SkyName?.ToLowerInvariant(),
                Shell: entry.OuterShellName?.ToLowerInvariant()))
            .OrderBy(static entry => entry.Level, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(pcMap, ps2Map);
    }

    [CorpusFact]
    public void CorpusLooseScenes_ResolveExactlyThirteenAuthoredMainOwners()
    {
        var manifest = FindShippingManifest(Ps2Build, "/SKATE4/Scripts/Levels.qb");
        Assert.SkipWhen(manifest == null, "THPS4 PS2 shipping Levels.qb is not available");
        var skate4Root = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
        var levelsRoot = Path.Combine(skate4Root, "Levels");
        var scenes = Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var resolved = scenes
            .Select(path => (Path: path,
                Success: Thps4Ps2LevelManifest.TryResolve(
                    path, out var composition, TestContext.Current.CancellationToken),
                Composition: composition))
            .Where(static item => item.Success)
            .ToArray();

        Assert.Equal(29, scenes.Length);
        Assert.Equal(13, resolved.Length);
        Assert.All(resolved, static item =>
        {
            Assert.NotNull(item.Composition);
            Assert.NotNull(item.Composition!.SkyScenePath);
        });
        Assert.Equal(2, resolved.Count(static item =>
            item.Composition!.OuterShellScenePath != null));

        var motox = Assert.Single(resolved, static item =>
            item.Composition!.ManifestEntry.LevelName.Equals(
                "motox", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("hof_Sky", motox.Composition!.ManifestEntry.SkyName, true);
        Assert.EndsWith("Hof_Sky.geom.ps2", motox.Composition.SkyScenePath!,
            StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain(resolved, static item =>
            item.Path.Contains("Can_Sky", StringComparison.OrdinalIgnoreCase)
            || item.Path.Contains("Pink_Sky", StringComparison.OrdinalIgnoreCase));
    }

    private string? FindShippingManifest(string build, string normalizedSuffix)
    {
        var candidates = paths.FindSampleFiles(build, "Levels.qb")
            .Where(path => path.Replace('\\', '/').EndsWith(
                normalizedSuffix, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static QbFile BuildManifest(
        params (string Structure, string Level, string? Sky, string? Shell)[] entries)
    {
        var tokens = new List<QbToken>();
        var items = new List<QbItem>();
        var localNames = new Dictionary<uint, string>();
        foreach (var entry in entries)
        {
            var structureChecksum = QbChecksum.HashLower(entry.Structure);
            localNames[structureChecksum] = entry.Structure;
            var start = tokens.Count;
            tokens.Add(Name(structureChecksum));
            tokens.Add(Token(QbTokenType.Equals));
            tokens.Add(Token(QbTokenType.StartStruct));
            tokens.AddRange(Field("level", entry.Level));
            if (entry.Sky != null)
            {
                tokens.AddRange(Field("sky", entry.Sky));
            }

            if (entry.Shell != null)
            {
                tokens.AddRange(Field("outer_shell", entry.Shell));
            }

            tokens.Add(Token(QbTokenType.EndStruct));
            tokens.Add(Token(QbTokenType.EndOfLine));
            items.Add(new QbItem
            {
                Kind = QbItemKind.Global,
                NameChecksum = structureChecksum,
                Name = entry.Structure,
                StartTokenIndex = start,
                EndTokenIndex = tokens.Count
            });
        }

        return new QbFile
        {
            FileName = "Levels.qb",
            Tokens = tokens,
            Items = items,
            LocalNames = localNames
        };
    }

    private static IReadOnlyList<QbToken> Field(string name, string value)
    {
        return
        [
            Name(QbChecksum.HashLower(name)),
            Token(QbTokenType.Equals),
            new QbToken { Type = QbTokenType.String, StringValue = value }
        ];
    }

    private static QbToken Name(uint checksum)
    {
        return new QbToken { Type = QbTokenType.Name, NameChecksum = checksum };
    }

    private static QbToken Token(QbTokenType type)
    {
        return new QbToken { Type = type };
    }
}
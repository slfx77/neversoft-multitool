// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Script;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A THPS3 level stores every piece of its scene, also those that only a script creates later, such as the overpass that
///     the earthquake brings down in Los Angeles. The game hides a piece at load when its EnvironmentObject node lacks
///     CreatedAtStart, unless the script of the restart where the skater starts creates it, and so does the export, with a
///     switch that shows them.
/// </summary>
public sealed class Thps3Ps2LevelPiecesTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private const string LosAngeles = "Levels/La/La.bsp";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Parse_LeavesOutThePiecesOfLosAngelesThatOnlyAScriptCreates()
    {
        var level = new FileSystemAssetSource(Retail("SKATE3/pre/LaBSP/" + LosAngeles));
        var start = Parse(level, null);
        var all = Parse(level, new Dictionary<string, bool> { [LevelNodes.ScriptedPartsId] = true });

        var group = Assert.Single(start.VisibilityGroups, static group => group.Id == LevelNodes.ScriptedPartsId);
        Assert.False(group.DefaultEnabled);
        Assert.False(group.IsEnabled);
        Assert.Equal(100, Absent(start).Count);
        Assert.Empty(Absent(all));
        Assert.True(Assert.Single(all.VisibilityGroups, static group => group.Id == LevelNodes.ScriptedPartsId).IsEnabled);
        // The start script creates the twelve traffic cones. Six cars and three pedestrians are there from the start, 3,697
        // triangles of models. The walls the loader hides are left out of both.
        Assert.Equal((42_738, 51_202), (start.TriangleCount, all.TriangleCount));
    }

    [Fact]
    public void Parse_LeavesOutTheSamePiecesWhenLosAngelesIsReadFromTheDisc()
    {
        var folder = Parse(new FileSystemAssetSource(Retail("SKATE3/pre/LaBSP/" + LosAngeles)), null);
        var wad = ArchiveAssetBackend.TryOpen(Retail("SKATE3.WAD"));
        Assert.NotNull(wad);
        using var wadOwner = wad.FileSystem;
        var package = wad.TryOpenNested(Assert.Single(wad.FindAllByName("LaBSP.pre")), Token);
        Assert.NotNull(package);
        using var packageOwner = package.FileSystem;
        var disc = Parse(new ArchiveAssetSource(package, Thps3Ps2LevelPackages.FindUnique(package.Entries, LosAngeles)!), null);

        Assert.Equal(Absent(folder).Order(), Absent(disc).Order());
        Assert.Equal(folder.TriangleCount, disc.TriangleCount);
    }

    [Fact]
    public void Read_FollowsAirportsRestartIntoTheScriptThatCreatesEveryArea()
    {
        var nodes = ScriptAssetParser.ParseQb(new FileSystemAssetSource(Retail("SKATE3/pre/Ap/Levels/Ap/Ap.qb")), Token);
        var scripts = Thps3Ps2LevelScripts.ReadBeside(new FileSystemAssetSource(Retail("SKATE3/Scripts/levels.qb")), Token);
        var restart = Thps3Ps2ParkRestart.Read(nodes, Token);
        Assert.Equal(QbChecksum.HashLower("APTRG_Restart_StartScript"), restart?.TriggerScript);

        var changes = Thps3Ps2LevelStart.Read(new Thps3ProQb(nodes, Token),
            [.. scripts.Select(script => new Thps3ProQb(script, Token))], restart!.TriggerScript!.Value, Token);

        Assert.Equal(["StartArea", "StartMidArea", "StartMidReflec", "LowArea", "MidArea", "MidReflec", "MidEndArea", "EndCorner",
            "EndArea"], changes.Take(9).Select(static change => change.Creates ? change.Prefix : null));
        // No goal is done, so the sign shows the start of the job.
        Assert.Equal(new Thps3Ps2LevelStart.Change(true, QbChecksum.HashLower("ScrollSign_Start"), null), changes[9]);
        Assert.DoesNotContain(changes, static change => change.Name == QbChecksum.HashLower("ScrollSign_Done"));
    }

    // The thirteen levels the PS2 level list loads. Airport's restart creates 514 of its pieces.
    [CorpusTheory]
    [InlineData("Ap", 10)]
    [InlineData("Burn", 0)]
    [InlineData("Can", 7)]
    [InlineData("Foun", 21)]
    [InlineData("La", 100)]
    [InlineData("Rio", 10)]
    [InlineData("Ros", 4)]
    [InlineData("SI", 51)]
    [InlineData("Shp", 82)]
    [InlineData("Sub", 13)]
    [InlineData("Tok", 80)]
    [InlineData("Tut", 73)]
    [InlineData("Ware", 0)]
    public void Parse_LeavesOutEveryPieceThatTheLevelCreatesLater(string level, int absent)
    {
        var document = Parse(new FileSystemAssetSource(Retail($"SKATE3/pre/{level}BSP/Levels/{level}/{level}.bsp")), null);

        Assert.Equal(absent, Absent(document).Count);
    }

    private static ModelDocument Parse(AssetSource level, IReadOnlyDictionary<string, bool>? choices) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = level,
            FileName = level.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(level.EntryName),
            SourceKind = ModelSourceKind.RenderWareBsp,
            VisibilityOverrides = choices,
            CancellationToken = Token
        });

    private static IReadOnlySet<int> Absent(ModelDocument document) =>
        Assert.IsType<RenderWareBspNativeSource>(document.NativeSource).AbsentSectors;

    private string Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail disc is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(path), $"The retail source {relative} is unavailable.");
        return path;
    }
}

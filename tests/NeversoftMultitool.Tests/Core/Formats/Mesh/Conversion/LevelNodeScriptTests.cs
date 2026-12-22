// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Cars and walkers face the node their path leads to, and those who stand keep the direction of their own node.</summary>
public sealed class LevelNodeScriptTests(TestPaths paths)
{
    private const string Pro4 = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)/SKATE4";
    private const string Underground = "Tony Hawk's Underground (2003-10-2, PS2 - Final)/SKATE5";
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)/DATAP";

    [Theory]
    [InlineData(Pro4, "sf2", "TRG_SF2_Ped_Random13", "TRG_Seal01")]
    [InlineData(Pro4, "Sch", "TRG_Parade_Float_Sea", null)]
    [InlineData(Pro4, "Lon", "TRG_Lon_Elephant01a", "TRG_Lon_Elephant01")] // the one that stays lies in a truck, toward its gate
    [InlineData(Underground, "NY", "TRG_NY_WalkPed04_JKU", "TRG_Lon_Pigeon03")]
    [InlineData(Underground, "NY", "TRG_NY_Car_Day_Ground_11", "TRG_Lon_Pigeon13")]
    [InlineData(Underground, "NJ", "TRG_Ped_Walking04", "TRG_G_COLLECT_Dealer03")]
    [InlineData(Underground2, "LA", "TRG_Ped69", null)]
    public void TryRead_TurnsWhatFollowsAPathAndLeavesTheRest(string build, string level, string follows, string? stays)
    {
        var nodes = Read(build, level);

        Assert.True(FacesNext(nodes, follows));
        if (stays is not null)
        {
            Assert.False(FacesNext(nodes, stays));
        }
    }

    [Fact]
    public void Toward_PointsTheFrontAtTheNextNode()
    {
        var turn = Assert.NotNull(LevelNodeScript.Toward(new Vector3(10, 5, 10), new Vector3(-90, 80, 10)));
        Assert.True(Vector3.Distance(-Vector3.UnitX, Vector3.Transform(Vector3.UnitZ, turn)) < 1e-5f);
        Assert.Null(LevelNodeScript.Toward(Vector3.One, Vector3.One + new Vector3(0, 50, 0)));
    }

    private static bool FacesNext(LevelNodes nodes, string name)
    {
        var (place, next) = nodes.People.Select(static person => (person.Name, person.Place, person.Next))
            .Concat(nodes.Models.Select(static model => (model.Name, model.Place, model.Next)))
            .Where(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(static item => (item.Place, item.Next)).Single();
        return Faces(place, Assert.NotNull(next));
    }

    private static bool Faces(Matrix4x4 place, Vector3 next)
    {
        var way = Vector3.Normalize((next - place.Translation) * new Vector3(1, 0, 1));
        return Vector3.Dot(way, Vector3.TransformNormal(Vector3.UnitZ, place)) > 0.999f;
    }

    private LevelNodes Read(string build, string level)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var parts = build.Split('/');
        var folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(parts[0]), parts[1]);
        var file = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, level + ".geom.ps2",
                new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault()
            : null;
        Assert.SkipWhen(file is null, $"The level {level} is unavailable.");
        return Assert.IsType<LevelNodes>(LevelNodes.TryRead(new FileSystemAssetSource(file!), null, TestContext.Current.CancellationToken));
    }
}

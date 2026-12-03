// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsGxPlacedLightingTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailAlcatrazCopUsesTheFloorHeightAndRotatedNormals()
    {
        const string rom = "Tony Hawk's American Sk8land (USA).nds";
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)", rom) ??
                   paths.FindSampleFile("Tony Hawk's American Sk8land (2005-11-15, DS - Final)", rom);
        Assert.SkipWhen(path is null, "The Sk8land cartridge is unavailable.");
        using var cart = ArchiveFileSystem.TryOpen(path);
        using var gob = cart!.TryOpenNested(cart.FindByPath("vvobj/generated/gob/main.gob")!);
        var token = TestContext.Current.CancellationToken;
        var sets = NdsLevelComposer.GroupSets(gob!, token);
        var placements = NdsLevelEntities.Parse(gob!.ReadEntry(gob.FindByPath("Level_Alcatraz_Collision.prp")!),
            sets.Keys.ToHashSet());
        var cop = Assert.Single(placements, p => p.ModelName == "cop");
        Assert.Equal(new NdsSk8landPlacement(7, 3743627, -475830, -1317179, 180), cop.Sk8land);
        Assert.True(NdsCollisionFile.TryParse(gob.ReadEntry(gob.FindByPath("Level_Alcatraz_Collision.lwc")!), out var world));
        var pose = NdsPlacedPose.ResolveSk8land(cop.Sk8land, world);
        Assert.True(pose.HasValue);
        Assert.Equal(-1336320, pose.Value.Z);
        var lightEntry = Assert.Single(gob.Entries, e => e.Crc == GobNames.Hash(@".\Level_Alcatraz_Visual.lights"));
        Assert.True(NdsLevelLights.TryRead(gob.ReadEntry(lightEntry), out var lights));
        Assert.True(lights!.TrySelect(pose.Value.X, pose.Value.Y, pose.Value.Z, out var slots));
        Assert.Equal(0x3BCAD581u, slots[0].VectorWord);
        Assert.Equal(0x79767AE5u, slots[1].VectorWord);

        var bytes = gob.ReadEntry(gob.FindByPath(NdsModelSet.GeometryName(cop.SetId, cop.SetId)[2..])!);
        Assert.True(NdsGeometryFile.TryParseValidated(bytes, out var geometry));
        var groups = NdsGxInterpreter.RunPlaced(bytes, geometry, new NdsGxPlacedLighting(slots, pose.Value.Basis));
        Assert.All(groups, g => Assert.False(g.UsesUnresolvedVertexState));
        // Original BGR555 greys at the first six VTX commands, using the two
        // grounded light words, the 180-degree basis and the display list's palette.
        int[] expected = [16, 9, 10, 10, 14, 16];
        Assert.Equal(expected.Select(c => new Vector4(c / 31f, c / 31f, c / 31f, 1)),
            groups[0].Vertices.Take(expected.Length).Select(v => v.Color));
    }

    [Fact]
    public void NormalUsesTheStoredActorBasisAndIgnoresPositionScale()
    {
        var yaw180 = new NdsGxDirectionMatrix(-4096, 0, 0, 0, -4096, 0, 0, 0, 4096);
        var gx = Interpreter(yaw180);
        gx.Execute(NdsGxCommand.MatrixMode, [2]);
        gx.Execute(NdsGxCommand.MatrixStore, [4]);
        gx.Execute(NdsGxCommand.MatrixIdentity, []);
        gx.Execute(NdsGxCommand.Normal, [511]);
        gx.Execute(NdsGxCommand.Vertex10, [0]);
        gx.Execute(NdsGxCommand.MatrixMode, [1]);
        gx.Execute(NdsGxCommand.MatrixRestore, [4]);
        gx.Execute(NdsGxCommand.MatrixMode, [2]);
        gx.Execute(NdsGxCommand.MatrixScale, [2048, 2048, 4096]);
        gx.Execute(NdsGxCommand.Normal, [511]);
        gx.Execute(NdsGxCommand.Vertex10, [1]);
        gx.Execute(NdsGxCommand.Color, [0x03E0]);
        gx.Execute(NdsGxCommand.Vertex10, [2]);

        var group = Assert.Single(gx.Groups);
        Assert.False(group.UsesUnresolvedVertexState);
        Assert.Equal(new Vector4(0, 0, 0, 1), group.Vertices[0].Color);
        // White diffuse (31) under a red (31) light: (31*31*510)>>14 = 29.
        Assert.Equal(new Vector4(29f / 31, 0, 0, 1), group.Vertices[1].Color);
        Assert.Equal(new Vector4(0, 1, 0, 1), group.Vertices[2].Color);
    }

    [CorpusFact]
    public void RetailEastLaGroundsAndLightsItsJanitorAndCrates()
    {
        const string rom = "Tony Hawk's American Sk8land (USA).nds";
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)", rom) ??
                   paths.FindSampleFile("Tony Hawk's American Sk8land (2005-11-15, DS - Final)", rom);
        Assert.SkipWhen(path is null, "The Sk8land cartridge is unavailable.");
        using var cart = ArchiveFileSystem.TryOpen(path);
        using var gob = cart!.TryOpenNested(cart.FindByPath("vvobj/generated/gob/main.gob")!);
        var names = NdsModelNaming.For(gob!);
        var placements = NdsLevelEntities.Parse(gob!.ReadEntry(gob.FindByPath("Level_EastLA_Collision.prp")!),
            names.Sets.Keys.ToHashSet()).Where(p => p.Sk8land is { Type: 10 }).ToArray();
        Assert.Equal(new[] { "janitor", "crate", "crate", "crate", "crate", "crate" },
            placements.Select(p => p.ModelName));
        Assert.True(NdsCollisionFile.TryParse(gob.ReadEntry(gob.FindByPath("Level_EastLA_Collision.lwc")!), out var world));
        var poses = placements.Select(p => NdsPlacedPose.ResolveSk8land(p.Sk8land, world)).ToArray();
        Assert.All(poses, p => Assert.True(p.HasValue));
        Assert.Equal(new[] { 574464, 154624, 148480, 154624, 173056, 173056 },
            poses.Select(p => p.GetValueOrDefault().Z));

        var token = TestContext.Current.CancellationToken;
        var rig = NdsEntityPlacer.ReadLights(gob, "Level_EastLA_Visual", token);
        Assert.NotNull(rig);
        var janitor = poses[0].GetValueOrDefault();
        Assert.True(rig.TrySelect(janitor.X, janitor.Y, janitor.Z, out var slots));
        Assert.Equal(0x01B4B59Du, slots[0].VectorWord);
        Assert.Equal(0x428976DCu, slots[1].VectorWord);
    }

    [CorpusTheory]
    [InlineData("HooverDam", true)]
    [InlineData("Rio", false)]
    public void RetailDownhillJamBarrelsUseTheInitialGroundedPose(string levelName, bool hooverDam)
    {
        const string build = "Tony Hawk's Downhill Jam (2006-10-24, DS - Final)";
        const string rom = "Tony Hawk's Downhill Jam (USA).nds";
        var path = paths.FindSampleFile(build, rom);
        Assert.SkipWhen(path is null, "The Downhill Jam cartridge is unavailable.");
        using var cart = ArchiveFileSystem.TryOpen(path);
        using var gob = cart!.TryOpenNested(cart.FindByPath("vvobj/generated/gob/main.gob")!);
        var token = TestContext.Current.CancellationToken;
        var names = NdsModelNaming.For(gob!);
        var stem = $"Level_{levelName}";
        var props = gob!.FindByPath(stem + "_Collision.prp");
        Assert.NotNull(props);
        var placements = NdsLevelEntities.Parse(gob.ReadEntry(props), names.Sets.Keys.ToHashSet())
            .Where(p => p.ModelName == "constructionbarrel").ToArray();
        Assert.Equal(hooverDam ? 20 : 22, placements.Length);
        Assert.All(placements, p => Assert.True(p.DownhillJamBarrel.HasValue));
        Assert.Equal(hooverDam ? 12 : 0, placements.Count(p => p.DownhillJamBarrel is { Degrees: 90 }));
        Assert.Equal(hooverDam ? 8 : 22, placements.Count(p => p.DownhillJamBarrel is { Degrees: 0 }));

        string visual = stem + "_Visual";
        var level = NdsLevelComposer.Compose(gob, NdsSetNames.Hash(visual), visual,
            NdsTextureLookup.Build(gob, token), names, placeEntities: true, token);
        Assert.NotNull(level);
        var world = Assert.IsType<NdsLevelNativeSource>(level.Document.NativeSource).Collision;
        var poses = placements.Select(p => NdsPlacedPose.ResolveDownhillJamBarrel(p.DownhillJamBarrel, world)).ToArray();
        Assert.All(poses, pose => Assert.True(pose.HasValue));
        int[] expected = hooverDam
            ? [22670792, 21383205, 21223686, 20950124, 20474019, 18986411, 20645883, 18619541, 17528895, 16338138,
                21714361, 18723395, 18248209, 15208723, 14375953, 12655610, 11021621, 9377945, 8640450, 8134721]
            : [1539411, 551936, 60851, -1305600, -1448125, -2306872, -4357541, -5109638, -6380798, -6478568, -6801452,
                -4620288, 1959025, -220340, -1477998, -4620288, -10572800, -12499609, -14493432, -1305600, 957583, -2124701];
        Assert.Equal(expected, poses.Select(p => p.GetValueOrDefault().Z));
        var lights = NdsEntityPlacer.ReadLights(gob, visual, token);
        Assert.NotNull(lights);
        Assert.True(lights.UsesDefaultRig);
        Assert.True(lights.TrySelect(0, 0, 0, out var slots));
        Assert.Equal(new NdsGxLight(0x000001FF, 0x00007FFF), slots[0]);
        Assert.Equal(new NdsGxLight(0x5FF00000, 0x40007FFF), slots[1]);
        Assert.True(NdsLevelSceneAdapter.TryAdapt(level.Document, rom, out var prepared, out var reason, token), reason);
        Assert.Equal(hooverDam ? 340 : 1003, prepared.Meshes.Count);
    }

    [Fact]
    public void PreservesEmissionAndDeclinesAnActiveSpecularMaterial()
    {
        var gx = Interpreter(NdsGxDirectionMatrix.Identity);
        gx.Execute(NdsGxCommand.SpecularEmission, [0x7FFF0000]);
        gx.Execute(NdsGxCommand.Normal, [511]);
        gx.Execute(NdsGxCommand.Vertex10, [0]);
        var group = Assert.Single(gx.Groups);
        Assert.Equal(Vector4.One, group.Vertices[0].Color);
        Assert.False(group.UsesUnresolvedVertexState);

        gx.Execute(NdsGxCommand.SpecularEmission, [1]);
        gx.Execute(NdsGxCommand.Normal, [511]);
        gx.Execute(NdsGxCommand.Vertex10, [1]);
        Assert.True(group.UsesUnresolvedVertexState);
    }

    private static NdsGxInterpreter Interpreter(NdsGxDirectionMatrix basis)
    {
        var slots = Enumerable.Range(0, 4).Select(i => new NdsGxLight(null, (uint)i << 30)).ToArray();
        slots[0] = new NdsGxLight(511, 31);
        var gx = new NdsGxInterpreter(new NdsGxPlacedLighting(slots, basis));
        gx.Execute(NdsGxCommand.PolygonAttr, [0x001F008F]);
        gx.Execute(NdsGxCommand.DiffuseAmbient, [0x7FFF]);
        gx.Execute(NdsGxCommand.SpecularEmission, [0]);
        gx.Execute(NdsGxCommand.BeginVertices, [0]);
        return gx;
    }
}

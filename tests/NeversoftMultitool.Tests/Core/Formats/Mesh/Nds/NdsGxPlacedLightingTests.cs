// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Gob;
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
        var pose = NdsSk8landPlacedPose.Resolve(cop.Sk8land, world);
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

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using ScenePrimitive = Slfx77.Multitool.Core.Models.ScenePrimitive;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3ProCompositionTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailHawkKeepsAllFourOriginalSkinsAndMasksOnlyTheCoveredBodyTriangles()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var folder = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "pre",
            "cas_male", "models", "skater_m");
        var files = new[] { "skater_m.skn", "shirt_sstshirt.skn", "pant_cargoshorts.skn" }
            .Select(name => Path.Combine(folder, name)).ToArray();
        Assert.SkipWhen(paths.SampleBuildsDir is null || files.Any(file => !File.Exists(file)), "Retail THPS3 PS2 Tony outfit unavailable.");
        var sources = files.Select(RwDffFile.Parse).ToArray();
        var body = sources[0].Geometries[1];
        var originalBody = body.Triangles.ToArray();
        var composed = Thps3ProComposition.Compose(sources[0], sources[1..]);

        Assert.Equal([2, 1, 0, 0], composed.GeometryOrigins.Select(origin => origin.InputIndex));
        Assert.Equal([0, 0, 1, 0], composed.GeometryOrigins.Select(origin => origin.SourceGeometryIndex));
        Assert.Equal([350, 567, 1648, 348], composed.Clump.Geometries.Select(geometry => geometry.Triangles.Length));
        var words = Assert.IsType<RwNeversoftGeometryData>(body.NeversoftGeometry).TriangleMasks.ToArray();
        var hidden = Enumerable.Range(0, words.Length).Where(slot => (words[slot] & 0x1058) != 0);
        Assert.Equal(hidden, composed.GeometryOrigins[2].DisabledTriangleSlots);
        Assert.Equal(originalBody, body.Triangles);
        for (var index = 0; index < composed.GeometryOrigins.Count; index++)
        {
            var origin = composed.GeometryOrigins[index];
            var owner = sources[origin.InputIndex];
            Assert.Same(owner.Atomics[origin.SourceAtomicIndex].SkinData, composed.Clump.Atomics[index].SkinData);
            Assert.Same(owner.Geometries[origin.SourceGeometryIndex].Materials, composed.Clump.Geometries[index].Materials);
            Assert.Equal(composed.Clump.Geometries[index].Triangles.Length, origin.SourceTriangleSlots.Distinct().Count());
        }
        var scaling = QbFile.Parse(Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), "SKATE3", "Scripts", "scaling.qb"));
        Assert.Same(composed, Thps3ProBodyWeight.Apply(composed, scaling, 1f));
        var adjusted = Thps3ProBodyWeight.Apply(composed, scaling, 0.97f);
        // Independent parent-space evaluation of the mixed influences on each original vertex zero.
        Vector3[] expected = [new(.9606211f, 1.8013276f, -8.002678f), new(-.00965065f, -5.2351443f, 11.35821f),
            new(2.2211979f, -5.2009706f, 14.09730f)];
        for (var index = 0; index < expected.Length; index++)
        {
            var geometry = adjusted.Clump.Geometries[index];
            Assert.InRange(Vector3.Distance(geometry.Vertices[0], expected[index]), 0f, 0.00003f);
            Assert.Same(composed.Clump.Geometries[index].Normals, geometry.Normals);
            Assert.NotEqual(composed.Clump.Geometries[index].Vertices[0], geometry.Vertices[0]);
        }
        // All three board coefficients are zero in scaling.qb.
        var board = composed.Clump.Geometries[3].Vertices;
        for (var index = 0; index < board.Length; index++)
        {
            Assert.InRange(Vector3.Distance(board[index], adjusted.Clump.Geometries[3].Vertices[index]), 0f, 0.00003f);
        }
    }

    [Fact]
    public void OnlyFirstIncomingRuntimeAtomicMasksEarlierPartsAndDrawStreamKeepsItsWinding()
    {
        var original = Model(Geometry(0, 1, 2));
        var garment = Model(Geometry(1, 2, 0), Geometry(2, 1, 0));
        var last = Model(Geometry(1, 1, 0));
        var result = Thps3ProComposition.Compose(original, [garment, last]);
        Assert.Equal([2, 1, 1, 0], result.GeometryOrigins.Select(origin => origin.InputIndex));
        Assert.Equal([0, 0, 1, 0], result.GeometryOrigins.Select(origin => origin.SourceAtomicIndex));
        Assert.Empty(result.GeometryOrigins[0].DisabledTriangleSlots);
        Assert.Empty(result.GeometryOrigins[1].DisabledTriangleSlots); // The first garment's own mask 2 never affected it.
        Assert.Equal([0], result.GeometryOrigins[2].DisabledTriangleSlots);
        Assert.Equal([0, 1], result.GeometryOrigins[3].DisabledTriangleSlots);
        Assert.Equal([1, 0], result.GeometryOrigins[0].SourceTriangleSlots);
        var first = result.Clump.Geometries[0].Triangles[0];
        Assert.Equal((3, 2, 0), (first.V0, first.V1, first.V2));

        var firstMerge = Thps3ProComposition.Compose(original, [garment]);
        Assert.Equal([1], firstMerge.GeometryOrigins[^1].DisabledTriangleSlots); // Uses mask 2 alone, not 1 | 2.
        Assert.Equal(2, original.Geometries[0].Triangles.Length);
    }

    [Fact]
    public void RefusesDifferentJointIdentityAndIndistinguishableVisibleAndHiddenSourceSlots()
    {
        var garment = Model(Geometry(1, 0, 0));
        var mismatch = Model(Geometry(0, 0, 0));
        mismatch.Atomics[0].SkinData!.Bones[0] = new(8, 0, 0, Matrix4x4.Identity);
        var rigError = Assert.Throws<InvalidDataException>(() => Thps3ProComposition.Compose(mismatch, [garment]));
        Assert.Contains("base rig at bone slot 0", rigError.Message);

        var ambiguous = Model(Geometry(0, 0, 1, repeated: true));
        var maskError = Assert.Throws<InvalidDataException>(() => Thps3ProComposition.Compose(ambiguous, [garment]));
        Assert.Contains("ambiguous triangle mask", maskError.Message);
    }

    [Fact]
    public void PartBindsUseTheActorJointsAndRetainTheirOwnMatrices()
    {
        var body = Model(Geometry(0, 0, 0));
        var part = Model(Geometry(0, 0, 0));
        var offset = Matrix4x4.CreateTranslation(1, 0, 0);
        var partSkin = part.Atomics[0].SkinData!;
        partSkin.Bones[0] = new(7, 0, 0, offset);
        var clump = Thps3ProComposition.Compose(body, [part]).Clump;
        Assert.Same(body.Atomics[0].SkinData, clump.BaseHierarchySkin);
        Assert.Same(partSkin, clump.Atomics[0].SkinData);
        var model = RwDffModelParser.Build("outfit", new RenderWareDffNativeSource(clump, null));
        Assert.Equal(Matrix4x4.Identity, Assert.Single(Assert.Single(model.Skeletons).Bones).InverseBindMatrix);
        var primitives = Assert.Single(model.Meshes).Primitives;
        Assert.Equal(offset, Assert.Single(primitives[0].Skin!.InverseBindMatrices!));
        Assert.Null(primitives[1].Skin!.InverseBindMatrices);
        var influences = primitives[0].Skin!.Influences[0];
        Assert.Equal((0, 1f), (influences.Joint0, influences.Weight0));

        var native = new DffPs2SkinMeshes();
        var draw = new ScenePrimitive("draw", [], []);
        native.Add(draw, primitives[0].Skin!.InverseBindMatrices);
        native.Add(draw, null);
        native.Add(draw, [offset]);
        var (meshes, nodes, scenes, skins) = native.Build(model, TestContext.Current.CancellationToken);
        Assert.Equal(3, meshes.Length);
        Assert.Equal(new int?[] { 1, 0, 1 }, nodes.Take(3).Select(node => node.SkinIndex));
        Assert.Equal([0, 1, 2, 3], Assert.Single(scenes).RootNodeIndices);
        Assert.Equal(2, skins.Length);
        Assert.Equal(skins[0].JointNodeIndices.ToArray(), skins[1].JointNodeIndices.ToArray());
        Assert.Equal(Matrix4x4.Identity, Assert.Single(skins[0].InverseBindMatrices));
        Assert.Equal(offset, Assert.Single(skins[1].InverseBindMatrices));

        partSkin.Bones[0] = new(7, 0, 0, Matrix4x4.CreateScale(0f));
        Assert.Contains("invalid inverse bind matrix", Assert.Throws<InvalidDataException>(
            () => Thps3ProComposition.Compose(body, [part])).Message);
    }

    private static RwGeometry Geometry(uint incoming, uint first, uint second, bool repeated = false)
    {
        var last = repeated ? 1 : 3;
        return new RwGeometry
        {
            Flags = 0, Vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ],
            Normals = null, UVs = null, Colors = null, BoundingSphere = Vector4.Zero,
            Triangles = [new(0, 1, 2, 0), new(0, 2, last, 0)],
            Materials = [new() { R = 255, G = 255, B = 255, A = 255, TextureName = "cloth", MaskName = null }],
            SourceBinMesh = new(0, 6, [new(0, [last, 2, 0, 2, 1, 0])]),
            NeversoftGeometry = new(ReadOnlyMemory<byte>.Empty, incoming, new uint[] { first, second }, new uint[] { 7 })
        };
    }

    private static RwDffClump Model(params RwGeometry[] geometries)
    {
        var skin = new RwSkinData
        {
            NumBones = 1, NumVertices = 4, BoneIndices = new byte[16],
            BoneWeights = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            Bones = [new(7, 0, 0, Matrix4x4.Identity)]
        };
        return new RwDffClump
        {
            SourceLibraryId = 0x310, NativePreviewUnsupportedReason = null,
            Frames = [new() { ParentIndex = -1, Flags = 0, LocalTransform = Matrix4x4.Identity }],
            Geometries = geometries, Atomics = geometries.Select((_, i) =>
                new RwAtomic { GeometryIndex = i, FrameIndex = 0, Flags = 5, SkinData = skin }).ToArray()
        };
    }
}

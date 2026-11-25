// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;
using ScenePoseBounds = Slfx77.Multitool.Core.Models.ScenePoseBounds;
using ScenePoseEvaluator = Slfx77.Multitool.Core.Models.ScenePoseEvaluator;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps4Ps2ShopModelTests(TestPaths paths)
{
    [Fact]
    public void FloatSkinKeepsAllThreeStoredWeightsAndJointIndices()
    {
        using var source = new MemoryStream();
        using var writer = new BinaryWriter(source);
        foreach (var field in new[] { 3, 4, 1, 0, 1, 1, 0x1234, 1 })
        {
            writer.Write(field); // Versions, no material records, one mesh in one group.
        }
        writer.Write(new byte[36]); // Checksum, LOD, empty hierarchy and sphere.
        writer.Write(0x5678);
        writer.Write((uint)Ps2MeshFlags.Skinned);
        writer.Write(new byte[40]); // Bounds.
        writer.Write(1);
        writer.Write(.5f);
        writer.Write(.375f);
        writer.Write(.125f);
        writer.Write(3);
        writer.Write(21);
        writer.Write(22);
        writer.Write(-2f);
        writer.Write(10f);
        writer.Write(7f);
        writer.Write(0x8000);

        var scene = Ps2SceneFile.Parse(source.ToArray());
        var vertex = Assert.Single(Assert.Single(Assert.Single(scene.MeshGroups).Meshes).Vertices);
        Assert.True(vertex.HasSkinData);
        Assert.True(vertex.IsStripRestart);
        Assert.Equal(new Vector3(-2, 10, 7), vertex.Position);
        Assert.Equal((3, 21, 22), (vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2));
        Assert.Equal((.5f, .375f, .125f), (vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2));
    }

    [Fact]
    public void StripBindingAddsRepeatedJointContributionsWithoutLosingDistinctLanes()
    {
        static Ps2Vertex Corner(Vector3 position, int j0, int j1, int j2) =>
            new(position, Vector3.UnitZ, 128, 128, 128, 128, 0, 0, true, false, false, false,
                j0, j1, j2, .5f, .375f, .125f, true);
        var mesh = new ModelMesh { Name = "body" };
        var primitive = Ps2SceneGeometryWriter.AddPs2StripPrimitive(mesh, "strip", 0,
            [Corner(Vector3.Zero, 13, 13, 22), Corner(Vector3.UnitX, 3, 21, 3), Corner(Vector3.UnitY, 3, 21, 22)],
            false, null, true, false, skeletonIndex: 0);
        Assert.NotNull(primitive?.Skin);
        Assert.Collection(primitive.Skin.Influences,
            a => Assert.Equal(new ModelBoneInfluences(13, 0, 22, 0, .875f, 0, .125f, 0), a),
            b => Assert.Equal(new ModelBoneInfluences(3, 21, 0, 0, .625f, .375f, 0, 0), b),
            c => Assert.Equal(new ModelBoneInfluences(3, 21, 22, 0, .5f, .375f, .125f, 0), c));
    }

    [CorpusFact]
    public void OriginalHumanAndHoverKeepTheSelectedDeckAndWeightedJangoShopPose()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS4 PS2 retail disc is unavailable.");
        var disc = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)"), "SKATE4.WAD");
        Assert.SkipWhen(!File.Exists(disc), "The THPS4 PS2 retail disc is unavailable.");
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(disc, token);
        Assert.NotNull(catalog);
        var jango = Assert.Single(catalog.Entries, e => e.Id == "jango");
        var assets = catalog.ReadInputs(jango, token);
        Assert.NotNull(assets.Deck);
        Assert.Null(assets.Grip);
        var sourceDeck = Assert.Single(Ps2TexFile.Parse(assets.Deck.Image.Bytes).Textures);
        var sourceSkin = Ps2SceneFile.Parse(assets.BodySkin.Bytes);
        var corners = sourceSkin.MeshGroups.SelectMany(g => g.Meshes).SelectMany(m => m.Vertices).ToArray();
        Assert.Equal(4547, corners.Length);
        Assert.Equal(582, corners.Count(v => v.BoneWeight2 > 0));

        var model = Thps4Ps2ShopModel.Build(catalog, jango, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, jango.Id, out var scene, out var reason, token), reason);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0f, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1f, out _, token));
        var rig = Assert.Single(model.Skeletons);
        Assert.Equal(50, rig.Bones.Count);
        Assert.Equal(0x580C0963u, rig.Bones[5].NativeChecksum); // Head.
        Assert.Equal(0xBE27CB0Bu, rig.Bones[47].NativeChecksum); // Board.
        Assert.Equal(16, model.Materials.Count);
        var metadata = Assert.Single(model.NativeMetadata.OfType<Thps4Ps2ShopMetadata>());
        Assert.Equal("Idle_Jango", metadata.IdleName);
        Assert.Equal(3.8f, metadata.IdleDurationSeconds, 4);
        var deckName = DrawName(model, 0x3C66E482, "board__");
        var bodyName = DrawName(model, 0x44551888, "body__");
        var (bytes, triangles) = ModelExportService.BuildGlbBytes(model);
        Assert.NotNull(bytes);
        Assert.Equal(model.TriangleCount, triangles);
        using var stream = new MemoryStream(bytes);
        var glb = ModelRoot.ReadGLB(stream);
        var idle = Assert.Single(glb.LogicalAnimations);
        Assert.Equal(metadata.IdleName, idle.Name);
        var deckDraw = Assert.Single(glb.LogicalMaterials, m => m.Name == deckName);
        var encodedDeck = deckDraw.FindChannel("BaseColor")?.Texture?.PrimaryImage;
        Assert.NotNull(encodedDeck);
        using var image = Image.Load<Rgba32>(encodedDeck.Content.Content.ToArray());
        Assert.Equal((sourceDeck.Width, sourceDeck.Height), (image.Width, image.Height));
        Assert.NotNull(sourceDeck.Pixels);
        var rgba = new byte[sourceDeck.Pixels.Length];
        image.CopyPixelDataTo(rgba);
        Assert.True(rgba.AsSpan().SequenceEqual(sourceDeck.Pixels));

        // World-space reference from the original float-skin weights, human.ske and the Q/T streams.
        // For each weighted joint, apply its inverse bind then its animated world transform.
        // The latter uses the mirror partner's local keys and the shop's X reflection.
        AssertAnimatedCorner(glb, idle, bodyName, new(-7.5625f, 57.5625f, -3.0625f),
            new(-9.440485f, 54.669791f, -2.095172f), new(-8.841062f, 50.870376f, -1.895971f));
        var hoverCorner = new Vector3(-1.625f, 6.1875f, 18.125f);
        AssertAnimatedCorner(glb, idle, deckName, hoverCorner, hoverCorner, hoverCorner);
    }

    private static string DrawName(ModelDocument model, uint texture, string prefix) =>
        model.Materials.First(m => m.Name.StartsWith(prefix, StringComparison.Ordinal) &&
            m.NativeMetadata.OfType<Ps2GsRenderMetadata>().Any(gs => gs.TextureChecksum == texture)).Name;

    private static void AssertAnimatedCorner(ModelRoot model, SharpGLTF.Schema2.Animation idle, string materialName, Vector3 bind,
        Vector3 atStart, Vector3 atHalf)
    {
        var draws = model.LogicalNodes.Where(node => node.Mesh != null)
            .SelectMany(node => node.Mesh!.Primitives.Where(p => p.Material?.Name == materialName)
                .Select(p => (Node: node, Draw: p)));
        var (node, draw) = draws.First(d => d.Draw.GetVertexAccessor("POSITION").AsVector3Array().Contains(bind));
        Assert.NotNull(node.Skin);
        Assert.Equal(50, node.Skin.JointsCount);
        var positions = draw.GetVertexAccessor("POSITION").AsVector3Array();
        var index = Enumerable.Range(0, positions.Count).First(i => positions[i] == bind);
        var joints = draw.GetVertexAccessor("JOINTS_0").AsVector4Array()[index];
        var weights = draw.GetVertexAccessor("WEIGHTS_0").AsVector4Array()[index];
        foreach (var (time, expected) in new[] { (0f, atStart), (.5f, atHalf) })
        {
            var world = Vector3.Zero;
            for (var i = 0; i < 4; i++)
            {
                if (weights[i] > 0f)
                {
                    var (joint, inverseBind) = node.Skin.GetJoint((int)joints[i]);
                    world += weights[i] * Vector3.Transform(bind, inverseBind * joint.GetWorldMatrix(idle, time));
                }
            }
            Assert.True(Vector3.Distance(world, expected) <= .005f,
                $"{materialName} at {time}s expected {expected}, found {world}.");
        }
    }
}

// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Manifest composition, prepared materials and static shell preservation without a GPU.</summary>
public sealed class Thps4PcParkSceneAdapterTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";

    [Theory]
    [InlineData(false, ModelAlphaMode.Opaque)]
    [InlineData(false, ModelAlphaMode.Mask)]
    [InlineData(false, ModelAlphaMode.Blend)]
    [InlineData(true, ModelAlphaMode.Opaque)]
    [InlineData(true, ModelAlphaMode.Mask)]
    [InlineData(true, ModelAlphaMode.Blend)]
    public void CopiesPreparedLayersAndMaterialModesWithoutChangingTheSource(bool shell, ModelAlphaMode mode)
    {
        var source = Create(shell);
        source.Materials[1].AlphaMode = mode;
        var vertices = source.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.Vertices.ToArray()).ToArray();
        var scene = Adapt(source);
        Assert.Equal("THPS4 Windows park", scene.SourceFormat);
        Assert.Equal("owned/Schscn.dat", scene.SourceIdentity);
        Assert.Equal(source.Name, scene.Name);
        AssertCopied(source, scene);
        Assert.Equal(NeutralSceneCopy.Alpha(mode), scene.Materials[1].AlphaMode);
        Assert.Equal(source.Materials[1].AlphaCutoff, scene.Materials[1].AlphaCutoff);
        Assert.Equal(source.Materials[1].DoubleSided, scene.Materials[1].DoubleSided);
        Assert.Equal(source.Materials[1].BaseColor, scene.Materials[1].BaseColor);
        Assert.All(scene.Materials, static material => Assert.True(material.Unlit));
        Assert.Equal(0, scene.Materials[1].Texture!.Value.ImageIndex);
        Assert.Equal(0, scene.Materials[1].Texture!.Value.SamplerIndex);
        var sourcePrimitives = source.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        for (var index = 0; index < vertices.Length; index++)
        {
            Assert.Equal(vertices[index], sourcePrimitives[index].Vertices);
        }
        source.Meshes[1].Primitives[0].Vertices[0] = default;
        source.Meshes[1].Primitives[0].Indices[0] = 2;
        Assert.Equal(new Vector3(0, 0, 0), scene.Meshes[1].Primitives[0].Vertices[0].Position);
        Assert.Equal(new Vector4(.25f, .5f, .75f, 1), scene.Meshes[1].Primitives[0].Vertices[0].Color);
        Assert.Equal(0, scene.Meshes[1].Primitives[0].Indices[0]);
    }

    [Fact]
    public void CreatedParkShellStaysInWorldAndFramingWhileOnlySkyFollowsTheCamera()
    {
        var token = TestContext.Current.CancellationToken;
        var scene = Adapt(Create(true));
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, useSourceCoordinates: true, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        var camera = new Vector3(80, 90, -100);
        presentation.Update(pose, new CameraFrame(CameraPose.LookAt(camera, Vector3.Zero, Vector3.UnitY),
            CameraLens.Orthographic(50, .01f, 1000), 1), token);
        Assert.True(presentation.IsSky(0));
        Assert.False(presentation.IsSky(1));
        Assert.False(presentation.IsSky(2));
        Assert.Equal(camera, presentation.GetWorldTransform(0).Translation);
        Assert.Equal(new Vector3(3, 4, 5), presentation.GetWorldTransform(1).Translation);
        Assert.Equal(new Vector3(-10, -20, -30), presentation.GetWorldTransform(2).Translation);
        var bounds = presentation.MeasurePreviewBounds(pose, token);
        Assert.NotNull(bounds);
        Assert.Equal(new Vector3(-10, -20, -30), bounds.Minimum);
        Assert.Equal(new Vector3(5, 6, 5), bounds.Maximum);
    }

    [Fact]
    public void DeclaredCollisionOverlayIsCopiedWithoutReplacingTheAuthoredLayers()
    {
        var source = Create(true);
        AddOverlay(source, 1);
        var scene = Adapt(source);
        AssertCopied(source, scene);
        var overlay = Assert.Single(scene.Meshes, static mesh => mesh.Name == "collision_overlay");
        Assert.Equal(SceneAlphaMode.Blend, scene.Materials[overlay.Primitives[0].MaterialIndex!.Value].AlphaMode);
        Assert.False(scene.Nodes[^1].Presentation?.IsSky == true);
    }

    [Theory]
    [InlineData("missing-composition")]
    [InlineData("duplicate-composition")]
    [InlineData("foreign-composition")]
    [InlineData("unknown-document-metadata")]
    [InlineData("bad-basename")]
    [InlineData("dotted-basename")]
    [InlineData("same-layer-names")]
    [InlineData("declared-shell-missing")]
    [InlineData("undeclared-shell")]
    [InlineData("empty-shell")]
    [InlineData("shell-is-sky")]
    [InlineData("main-is-sky")]
    [InlineData("sky-is-static")]
    [InlineData("sky-rank")]
    [InlineData("unknown-main")]
    [InlineData("duplicate-sector")]
    [InlineData("unknown-material")]
    [InlineData("lit-material")]
    [InlineData("overlay-without-owner")]
    [InlineData("overlay-count")]
    public void RefusesIncompleteOrUnsupportedCompositionBeforePublication(string defect)
    {
        var source = Create(true, defect);
        Assert.False(Thps4PcParkSceneAdapter.TryAdapt(source, "owned", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void DoesNotAdoptThug2OrStandaloneScenesAndCancellationEscapes()
    {
        var source = Create(false);
        Assert.False(Thug2XbxParkSceneAdapter.TryAdapt(source, "owned", out _, out _, TestContext.Current.CancellationToken));
        source.NativeMetadata.Clear();
        Assert.False(Thps4PcParkSceneAdapter.TryAdapt(source, "owned", out _, out _, TestContext.Current.CancellationToken));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        SharedDocument? scene = null;
        Assert.Throws<OperationCanceledException>(() => Thps4PcParkSceneAdapter.TryAdapt(Create(true), "owned",
            out scene, out _, stop.Token));
        Assert.Null(scene);
    }

    /// <summary>
    ///     The counts are without the parts that a script shows later (9,771 triangles in the college, 2,222 in the parks), and with
    ///     further passes that are surfaces of their own, cars, and people.
    /// </summary>
    [CorpusTheory]
    [InlineData("sch", 81_107, 0)]
    [InlineData("sk4ed", 43_195, 10_097)]
    [InlineData("sk4ed2", 43_127, 10_027)]
    public void OriginalCollegeAndBothCreatedParksKeepEveryPreparedDraw(string stem, int triangles, int shellTriangles)
    {
        var path = paths.FindSampleFile(Build, stem + "scn.dat");
        Assert.SkipWhen(path is null, "Original THPS4 Windows park is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var source = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = stem,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        Assert.Equal(triangles, source.TriangleCount);
        Assert.True(Thps4PcParkSceneAdapter.TryAdapt(source, path, out var scene, out var reason, token), reason);
        AssertCopied(source, scene);
        Assert.Equal(shellTriangles, scene.Meshes.Where(static mesh => mesh.Name.StartsWith("shell__", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives).Sum(static primitive => primitive.Indices.Count / 3));
        foreach (var node in scene.Nodes.Where(static node => node.MeshIndex.HasValue))
        {
            var mesh = scene.Meshes[node.MeshIndex!.Value];
            Assert.Equal(mesh.Name.StartsWith("sky__", StringComparison.Ordinal), node.Presentation?.IsSky == true);
        }
        Assert.Contains(scene.Materials, static material => material.AlphaMode == SceneAlphaMode.Blend);
        Assert.Contains(scene.Materials, static material => material.AlphaMode == SceneAlphaMode.Mask);
    }

    private static SharedDocument Adapt(SourceDocument source)
    {
        Assert.True(Thps4PcParkSceneAdapter.TryAdapt(source, "owned/Schscn.dat", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        return scene;
    }

    private static void AssertCopied(SourceDocument source, SharedDocument scene)
    {
        Assert.Equal(source.Meshes.Count, scene.Meshes.Count);
        Assert.Equal(source.Nodes.Count, scene.Nodes.Count);
        Assert.Equal(source.Materials.Count, scene.Materials.Count);
        Assert.Equal(source.Textures.Count, scene.Images.Count);
        Assert.Equal(source.TriangleCount, scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.Indices.Count / 3));
        for (var meshIndex = 0; meshIndex < source.Meshes.Count; meshIndex++)
        {
            var sourceDraws = source.Meshes[meshIndex].Primitives.Where(static primitive => primitive.Indices.Length != 0).ToArray();
            var actualDraws = scene.Meshes[meshIndex].Primitives;
            Assert.Equal(sourceDraws.Length, actualDraws.Count);
            for (var draw = 0; draw < sourceDraws.Length; draw++)
            {
                var expected = sourceDraws[draw];
                var actual = actualDraws[draw];
                Assert.Equal(expected.MaterialIndex, actual.MaterialIndex);
                Assert.Equal(expected.Indices, actual.Indices);
                Assert.Equal(expected.Vertices.Select(static vertex => vertex.Position), actual.Vertices.Select(static vertex => vertex.Position));
                Assert.Equal(expected.Vertices.Select(static vertex => vertex.Normal), actual.Vertices.Select(static vertex => vertex.Normal));
                Assert.Equal(expected.Vertices.Select(static vertex => Vector4.Clamp(vertex.Color, Vector4.Zero, Vector4.One)),
                    actual.Vertices.Select(static vertex => vertex.Color));
                for (var corner = 0; corner < expected.Vertices.Length; corner++)
                {
                    var uv = expected.Vertices[corner].TexCoord;
                    Assert.Equal(float.IsFinite(uv.X) && float.IsFinite(uv.Y) ? uv : Vector2.Zero, actual.Vertices[corner].TexCoord);
                }
            }
        }
        for (var index = 0; index < source.Nodes.Count; index++)
        {
            Assert.Equal(source.Nodes[index].MeshIndex, scene.Nodes[index].MeshIndex);
            Assert.Equal(source.Nodes[index].Transform, scene.Nodes[index].LocalTransform);
            Assert.Equal(source.Nodes[index].ChildNodeIndices, scene.Nodes[index].Children);
        }
    }

    private static SourceDocument Create(bool shell, string? defect = null)
    {
        var sector = new XbxSector { Name = "terrain", Checksum = 1, Meshes = [] };
        var raw = new ParsedScene { Materials = [], Sectors = defect == "duplicate-sector" ? [sector, sector] : [sector], Links = [] };
        var document = SourceDocument.CreateNative("Created Park", ModelSourceKind.XbxScene, new XbxSceneNativeSource(raw, null));
        var skyName = defect switch
        {
            "bad-basename" => "folder/Skyscn.dat",
            "dotted-basename" => "Sky.scn.dat",
            "same-layer-names" => "Schscn.dat",
            _ => "Skyscn.dat"
        };
        var composition = new Thps4PcLevelCompositionMetadata("Level_Sch", "Schscn.dat", skyName,
            shell && defect != "undeclared-shell" ? "Shellscn.dat" : null);
        if (defect != "missing-composition")
        {
            document.NativeMetadata.Add(composition);
        }
        if (defect == "duplicate-composition")
        {
            document.NativeMetadata.Add(composition);
        }
        if (defect == "foreign-composition")
        {
            document.NativeMetadata.Clear();
            document.NativeMetadata.Add(new Thug2XbxLevelCompositionMetadata("xbox_prx", "thug2_xbox_final_packed_prx",
                "DJ", "DJ.scn.xbx", "DJ_sky.scn.xbx", false));
        }
        if (defect == "unknown-document-metadata")
        {
            document.NativeMetadata.Add(new UnknownMetadata());
        }
        document.Textures.Add(new ModelTexture
        {
            Name = "prepared",
            PngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jH1sAAAAASUVORK5CYII=")
        });
        var count = shell && defect != "declared-shell-missing" ? 3 : 2;
        for (var index = 0; index < count; index++)
        {
            var name = index switch { 0 => "sky__dome", 1 => defect == "unknown-main" ? "unowned" : "terrain", _ => "shell__arena" };
            var material = new RenderMaterial { Name = name, TextureIndex = 0, BaseColor = new Vector4(.2f, .4f, .6f, .8f), AlphaCutoff = .3f, DoubleSided = false };
            if (index == 1 && defect == "lit-material")
            {
                material.Unlit = false;
            }
            if (index == 1 && defect == "unknown-material")
            {
                material.NativeMetadata.Add(new UnknownMetadata());
            }
            document.Materials.Add(material);
            var mesh = new ModelMesh { Name = name };
            var primitive = Triangle(name, index);
            if (index == 0 && defect != "sky-is-static" || index == 1 && defect == "main-is-sky"
                || index == 2 && defect == "shell-is-sky")
            {
                primitive.NativeMetadata.Add(new PsxSkyRenderMetadata(LayerIndex: defect == "sky-rank" ? 1 : 0));
            }
            if (index != 2 || defect != "empty-shell")
            {
                mesh.Primitives.Add(primitive);
            }
            var placement = index switch { 0 => Vector3.Zero, 1 => new Vector3(3, 4, 5), _ => new Vector3(-10, -20, -30) };
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh, Matrix4x4.CreateTranslation(placement));
        }
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        if (defect is "overlay-without-owner" or "overlay-count")
        {
            AddOverlay(document, defect == "overlay-count" ? 2 : 1);
            if (defect == "overlay-without-owner")
            {
                document.NativeMetadata.RemoveAll(static value => value is CollisionOverlayRenderMetadata);
            }
        }
        return document;
    }

    private static void AddOverlay(SourceDocument document, int declaredTriangles)
    {
        var mesh = new ModelMesh { Name = "collision_overlay" };
        mesh.Primitives.Add(Triangle(mesh.Name, document.Materials.Count));
        document.Materials.Add(new RenderMaterial { Name = mesh.Name, AlphaMode = ModelAlphaMode.Blend });
        ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
        document.NativeMetadata.Add(new CollisionOverlayRenderMetadata("Schcol.dat", 1, declaredTriangles));
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static ModelPrimitive Triangle(string name, int material) => new()
    {
        Name = name,
        MaterialIndex = material,
        Vertices =
        [
            new(Vector3.Zero, Vector3.UnitZ, new Vector4(.25f, .5f, .75f, 1), new Vector2(-2, 3)),
            new(new Vector3(2, 0, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitX),
            new(new Vector3(0, 2, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitY)
        ],
        Indices = [0, 1, 2]
    };

    private sealed record UnknownMetadata() : NativeRenderMetadata("unknown");
}

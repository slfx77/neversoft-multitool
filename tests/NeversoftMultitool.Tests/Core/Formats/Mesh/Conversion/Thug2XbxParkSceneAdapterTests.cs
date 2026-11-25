// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Helpers;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Prepared park projection and source ownership boundaries; no GPU or game-renderer equivalence is claimed.</summary>
public sealed class Thug2XbxParkSceneAdapterTests(TestPaths paths)
{
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";

    [Theory]
    [InlineData(ModelAlphaMode.Opaque)]
    [InlineData(ModelAlphaMode.Mask)]
    [InlineData(ModelAlphaMode.Blend)]
    public void PreparedBanksCornersAndMaterialsAreCopiedWithoutReinterpretation(ModelAlphaMode mode)
    {
        var source = Create();
        source.Materials[1].AlphaMode = mode;
        var scene = Adapt(source);
        Assert.Equal("THUG2 park", scene.SourceFormat);
        Assert.Equal("retained.prx::levels/TR/TR.scn.xbx", scene.SourceIdentity);
        Assert.Equal(source.Name, scene.Name);
        Assert.Equal(source.Nodes[1].Transform, scene.Nodes[1].LocalTransform);
        Assert.Equal(source.Scenes[0].RootNodeIndices, scene.Scenes[0].RootNodeIndices);
        Assert.Equal(source.Meshes.Count, scene.Meshes.Count);
        for (var index = 0; index < source.Meshes.Count; index++)
        {
            var expected = Assert.Single(source.Meshes[index].Primitives);
            var actual = Assert.Single(scene.Meshes[index].Primitives);
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.MaterialIndex, actual.MaterialIndex);
            Assert.Equal(expected.Indices, actual.Indices);
            Assert.Equal(expected.Vertices.Select(static value => value.Position), actual.Vertices.Select(static value => value.Position));
            Assert.Equal(expected.Vertices.Select(static value => value.Normal), actual.Vertices.Select(static value => value.Normal));
            Assert.Equal(expected.Vertices.Select(static value => value.Color), actual.Vertices.Select(static value => value.Color));
            Assert.Equal(expected.Vertices.Select(static value => value.TexCoord), actual.Vertices.Select(static value => value.TexCoord));
            Assert.Equal(expected.SecondaryTexCoords, Assert.Single(actual.AdditionalTextureCoordinates).Values);
            Assert.Equal(source.Textures[index].PngBytes, scene.Images[index].CopyContent());
            Assert.Equal(index, scene.Materials[index].Texture!.Value.ImageIndex);
            Assert.Equal(source.Materials[index].BaseColor, scene.Materials[index].BaseColor);
            Assert.Equal(source.Materials[index].AlphaCutoff, scene.Materials[index].AlphaCutoff);
            Assert.Equal(source.Materials[index].DoubleSided, scene.Materials[index].DoubleSided);
            Assert.True(scene.Materials[index].Unlit);
            Assert.Null(scene.Materials[index].RenderState);
        }
        Assert.Equal(NeutralSceneCopy.Alpha(mode), scene.Materials[1].AlphaMode);
        Assert.Equal(SceneTextureWrap.ClampToEdge, scene.Samplers[1].WrapU);
        Assert.Equal(SceneTextureWrap.MirroredRepeat, scene.Samplers[1].WrapV);
        Assert.Equal(SceneTextureFilter.Nearest, scene.Samplers[1].MinFilter);
        Assert.Null(scene.Materials[1].ExtrasJson);
        Assert.Equal("additive", Assert.Single(source.Materials[1].NativeMetadata.OfType<XbxMaterialRenderMetadata>()).BakedRecipe);
        Assert.Single(source.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
        Assert.Single(source.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());

        // Mutation after publication cannot change the scene's geometry, material, roots or encoded image bytes.
        var savedVertex = scene.Meshes[1].Primitives[0].Vertices[0];
        var savedImage = scene.Images[1].CopyContent();
        source.Meshes[1].Primitives[0].Vertices[0] = default;
        source.Meshes[1].Primitives[0].Indices[0] = 2;
        source.Textures[1].PngBytes![0] = 0;
        source.Materials[1].BaseColor = Vector4.Zero;
        source.Scenes[0].RootNodeIndices.Clear();
        Assert.Equal(savedVertex, scene.Meshes[1].Primitives[0].Vertices[0]);
        Assert.Equal(0, scene.Meshes[1].Primitives[0].Indices[0]);
        Assert.Equal(savedImage, scene.Images[1].CopyContent());
        Assert.NotEqual(Vector4.Zero, scene.Materials[1].BaseColor);
        Assert.Equal(2, scene.Scenes[0].RootNodeIndices.Count);
    }

    [Fact]
    public void OverbrightColorsUseExistingPortableLaneWithoutChangingRawSource()
    {
        var source = Create();
        var primitive = source.Meshes[1].Primitives[0];
        var raw = new Vector4(1.9921875f, .25f, -.125f, 1.5f);
        primitive.Vertices[0] = primitive.Vertices[0] with { Color = raw };
        var scene = Adapt(source);
        Assert.Equal(new Vector4(1, .25f, 0, 1), scene.Meshes[1].Primitives[0].Vertices[0].Color);
        Assert.Equal(primitive.Vertices[1].Color, scene.Meshes[1].Primitives[0].Vertices[1].Color);
        Assert.Equal(raw, primitive.Vertices[0].Color);
        Assert.Equal(Vector3.Zero, primitive.Vertices[0].PsxPrimitiveFlags);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void NonfiniteUvPairsMatchTheCompatibilityAccessorWithoutChangingSource(bool secondary, bool overbright)
    {
        var source = Create();
        var original = source.Meshes[1].Primitives[0];
        var primitive = new ModelPrimitive
        {
            Name = original.Name,
            MaterialIndex = original.MaterialIndex,
            Vertices = original.Vertices,
            Indices = original.Indices,
            SecondaryTexCoords = secondary
                ? [new Vector2(.25f, float.NaN), new Vector2(float.NegativeInfinity, .75f), new Vector2(2, 3)] : null
        };
        source.Meshes[1].Primitives[0] = primitive;
        primitive.Vertices[0] = primitive.Vertices[0] with
        {
            TexCoord = new Vector2(float.NaN, .25f),
            Color = overbright ? new Vector4(1.5f, .2f, .3f, 1) : Vector4.One
        };
        primitive.Vertices[1] = primitive.Vertices[1] with { TexCoord = new Vector2(.75f, float.PositiveInfinity) };
        var rawVertices = primitive.Vertices.ToArray();
        var rawSecondary = primitive.SecondaryTexCoords?.ToArray();

        var scene = Adapt(source);
        var actual = scene.Meshes[1].Primitives[0];
        Assert.Equal(Vector2.Zero, actual.Vertices[0].TexCoord);
        Assert.Equal(Vector2.Zero, actual.Vertices[1].TexCoord);
        Assert.Equal(rawVertices[2].TexCoord, actual.Vertices[2].TexCoord);
        Assert.Equal(primitive.Indices, actual.Indices);
        Assert.Equal(rawVertices.Select(static vertex => vertex.Position), actual.Vertices.Select(static vertex => vertex.Position));

        // Exercise the actual viewer-intent exporter rather than restating its sanitizer as the oracle.
        var (bytes, triangles) = ModelExportService.BuildGlbBytes(source);
        Assert.NotNull(bytes);
        Assert.Equal(2, triangles);
        using var stream = new MemoryStream(bytes);
        var model = ModelRoot.ReadGLB(stream);
        var exported = Assert.Single(Assert.Single(model.LogicalMeshes, static mesh => mesh.Name == "level__surface").Primitives);
        var indices = exported.GetIndices().Select(static index => (int)index).ToArray();
        var uv0 = exported.GetVertexAccessor("TEXCOORD_0").AsVector2Array();
        Assert.Equal(indices.Select(index => uv0[index]), actual.Indices.Select(index => actual.Vertices[index].TexCoord));
        if (secondary)
        {
            var copied = Assert.Single(actual.AdditionalTextureCoordinates).Values;
            Assert.Equal(Vector2.Zero, copied[0]);
            Assert.Equal(Vector2.Zero, copied[1]);
            Assert.Equal(new Vector2(2, 3), copied[2]);
            var uv1 = exported.GetVertexAccessor("TEXCOORD_1").AsVector2Array();
            Assert.Equal(indices.Select(index => uv1[index]), actual.Indices.Select(index => copied[index]));
        }
        else
        {
            Assert.Empty(actual.AdditionalTextureCoordinates);
            Assert.Null(exported.GetVertexAccessor("TEXCOORD_1"));
        }
        Assert.Equal(rawVertices, primitive.Vertices);
        Assert.Equal(rawSecondary, primitive.SecondaryTexCoords);
    }

    [Fact]
    public void CameraMovesOnlySkyAndFramingKeepsMainBounds()
    {
        var token = TestContext.Current.CancellationToken;
        var scene = Adapt(Create());
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, useSourceCoordinates: true, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        var camera = new Vector3(20, 30, -40);
        presentation.Update(pose, new CameraFrame(CameraPose.LookAt(camera, Vector3.Zero, Vector3.UnitY),
            CameraLens.Orthographic(10, .01f, 1000), 1), token);
        Assert.True(presentation.IsSky(0));
        Assert.False(presentation.IsSky(1));
        Assert.Equal(camera, presentation.GetWorldTransform(0).Translation);
        Assert.Equal(new Vector3(3, 4, 5), presentation.GetWorldTransform(1).Translation);
        var bounds = presentation.MeasurePreviewBounds(pose, token);
        Assert.NotNull(bounds);
        Assert.Equal(new Vector3(3, 4, 5), bounds.Minimum);
        Assert.Equal(new Vector3(5, 6, 5), bounds.Maximum);
        Assert.Equal(Matrix4x4.Identity, scene.Nodes[0].LocalTransform);
    }

    [Theory]
    [InlineData("missing-composition")]
    [InlineData("unknown-layout")]
    [InlineData("unknown-document")]
    [InlineData("unknown-material")]
    [InlineData("lit")]
    [InlineData("missing-image")]
    [InlineData("unknown-primitive")]
    [InlineData("ranked-sky")]
    [InlineData("colored-sky")]
    [InlineData("nested-sky")]
    [InlineData("mixed-sky")]
    [InlineData("skin")]
    [InlineData("morph")]
    [InlineData("uv-motion")]
    [InlineData("color-pulse")]
    [InlineData("packet-color")]
    public void UnsupportedPreparedBehaviorRefusesWithoutPartialScene(string defect)
    {
        var source = Create(defect);
        var before = source.Meshes[1].Primitives[0].Vertices.ToArray();
        Assert.False(Thug2XbxParkSceneAdapter.TryAdapt(source, "owned", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(before, source.Meshes[1].Primitives[0].Vertices);
        Assert.Equal(2, source.Meshes.Count);
    }

    [Fact]
    public void UnreferencedAndEmptyDrawMaterialsDoNotBroadenTheVisibleCapabilityGate()
    {
        var source = Create();
        source.Materials.Add(new RenderMaterial { Name = "unused", Unlit = false });
        source.Materials[^1].NativeMetadata.Add(new UnknownMetadata());
        var empty = new ModelPrimitive { Name = "empty", MaterialIndex = 2, Vertices = [], Indices = [] };
        source.Meshes[1].Primitives.Add(empty);
        var hidden = new ModelMesh { Name = "unreferenced" };
        hidden.Primitives.Add(Triangle(2));
        source.Meshes.Add(hidden);
        var scene = Adapt(source);
        Assert.Equal(3, scene.Materials.Count);
        Assert.Equal(3, scene.Meshes.Count);
        Assert.Single(scene.Meshes[1].Primitives);
        Assert.Same(empty, source.Meshes[1].Primitives[1]);
        Assert.DoesNotContain(scene.Nodes, static node => node.MeshIndex == 2);
    }

    [Fact]
    public void MalformedIndicesAndCancellationNeverPublishAScene()
    {
        var source = Create();
        source.Meshes[1].Primitives[0].Indices[0] = 999;
        SharedDocument? result = null;
        Assert.Throws<InvalidDataException>(() => Thug2XbxParkSceneAdapter.TryAdapt(source, "owned", out result,
            out _, TestContext.Current.CancellationToken));
        Assert.Null(result);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => Thug2XbxParkSceneAdapter.TryAdapt(Create(), "owned", out result,
            out _, stop.Token));
        Assert.Null(result);
    }

    [CorpusTheory]
    [InlineData("TR")]
    [InlineData("DJ")]
    public void OriginalPreparedMainAndSkyReachNativeWithoutLosingDraws(string stem)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original Xbox THUG2 unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Xbox));
        var path = FileSystemAssetSource.FindRelativeFile(root, $"data/pre/{stem}scn/levels/{stem}/{stem}.scn.xbx");
        Assert.SkipWhen(path is null, "Original extracted Xbox park unavailable.");
        var token = TestContext.Current.CancellationToken;
        var source = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = stem,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        Assert.True(Thug2XbxParkSceneAdapter.TryAdapt(source, path, out var scene, out var reason, token), reason);
        Assert.Equal(source.Meshes.Count, scene.Meshes.Count);
        Assert.Equal(source.TriangleCount, scene.Meshes.Sum(static mesh => mesh.Primitives.Sum(static primitive => primitive.Indices.Count / 3)));
        Assert.Equal(source.Textures.Count, scene.Images.Count);
        Assert.Contains(scene.Nodes, static node => node.Presentation?.IsSky == true);
        Assert.Contains(scene.Nodes, static node => node.Presentation?.IsSky != true && node.MeshIndex.HasValue);
        Assert.Contains(scene.Materials, static material => material.AlphaMode == SceneAlphaMode.Blend);
        for (var mesh = 0; mesh < source.Meshes.Count; mesh++)
        {
            Assert.Equal(source.Meshes[mesh].Primitives.Count, scene.Meshes[mesh].Primitives.Count);
            for (var draw = 0; draw < source.Meshes[mesh].Primitives.Count; draw++)
            {
                var expected = source.Meshes[mesh].Primitives[draw];
                var actual = scene.Meshes[mesh].Primitives[draw];
                Assert.Equal(expected.MaterialIndex, actual.MaterialIndex);
                Assert.Equal(expected.Indices, actual.Indices);
                Assert.Equal(expected.Vertices.Select(static vertex => Vector4.Clamp(vertex.Color, Vector4.Zero, Vector4.One)),
                    actual.Vertices.Select(static vertex => vertex.Color));
                for (var corner = 0; corner < expected.Vertices.Length; corner++)
                {
                    var uv = expected.Vertices[corner].TexCoord;
                    Assert.Equal(float.IsFinite(uv.X) && float.IsFinite(uv.Y) ? uv : Vector2.Zero,
                        actual.Vertices[corner].TexCoord);
                }
            }
        }
    }

    private static SharedDocument Adapt(SourceDocument source)
    {
        Assert.True(Thug2XbxParkSceneAdapter.TryAdapt(source, "retained.prx::levels/TR/TR.scn.xbx",
            out var scene, out var reason, TestContext.Current.CancellationToken), reason);
        return scene;
    }

    private static SourceDocument Create(string? defect = null)
    {
        var source = SourceDocument.CreateNative("Training", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(new ParsedXbxScene { Materials = [], Sectors = [], Links = [] }, null));
        if (defect != "missing-composition")
        {
            source.NativeMetadata.Add(new Thug2XbxLevelCompositionMetadata(defect == "unknown-layout" ? "other" : "xbox_prx",
                "thug2_xbox_final_packed_prx", "Training", "TR.scn.xbx", "TR_sky.scn.xbx", false));
        }
        source.NativeMetadata.Add(new CollisionOverlayRenderMetadata("TR.col.xbx", 1, 1));
        if (defect == "unknown-document")
        {
            source.NativeMetadata.Add(new UnknownMetadata());
        }
        for (var index = 0; index < 2; index++)
        {
            source.Materials.Add(new RenderMaterial
            {
                Name = index == 0 ? "sky__surface" : "level__surface",
                BaseColor = new Vector4(.2f, .4f, .8f, .75f),
                TextureIndex = index,
                AlphaMode = ModelAlphaMode.Blend,
                AlphaCutoff = .3f,
                DoubleSided = index == 0
            });
            source.Textures.Add(new ModelTexture
            {
                Name = index == 0 ? "sky__same-checksum" : "level__same-checksum",
                NativeChecksum = 123,
                PngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jH1sAAAAASUVORK5CYII="),
                NearestFilter = true,
                WrapU = ModelTextureWrap.ClampToEdge,
                WrapV = ModelTextureWrap.MirroredRepeat
            });
            var mesh = new ModelMesh { Name = source.Materials[index].Name };
            var primitive = Triangle(index, index == 1 ? defect : null);
            if (index == 0)
            {
                primitive.NativeMetadata.Add(new PsxSkyRenderMetadata(
                    defect == "colored-sky" ? 0x123456u : null, defect == "ranked-sky" ? 1 : 0));
            }
            mesh.Primitives.Add(primitive);
            source.Meshes.Add(mesh);
            source.Nodes.Add(new ModelNode
            {
                Name = mesh.Name,
                MeshIndex = index,
                Transform = index == 0 ? Matrix4x4.Identity : Matrix4x4.CreateTranslation(3, 4, 5)
            });
        }
        source.Materials[1].NativeMetadata.Add(new XbxMaterialRenderMetadata(1, 2, 77, true, 4, 5, 123,
            Pass0BlendMode: 1, PassCount: 2, BakedRecipe: "additive"));
        if (defect == "unknown-material")
        {
            source.Materials[1].NativeMetadata.Add(new UnknownMetadata());
        }
        if (defect == "lit")
        {
            source.Materials[1].Unlit = false;
        }
        if (defect == "missing-image")
        {
            source.Materials[1].TextureIndex = 9;
        }
        if (defect == "unknown-primitive")
        {
            source.Meshes[1].Primitives[0].NativeMetadata.Add(new UnknownMetadata());
        }
        if (defect == "mixed-sky")
        {
            source.Meshes[0].Primitives.Add(Triangle(0));
        }
        if (defect == "nested-sky")
        {
            source.Nodes[1].ChildNodeIndices.Add(0);
        }
        var scene = new ModelScene { Name = source.Name };
        scene.RootNodeIndices.AddRange([0, 1]);
        source.Scenes.Add(scene);
        return source;
    }

    private static ModelPrimitive Triangle(int material, string? defect = null)
    {
        ModelVertex[] vertices =
        [
            new(Vector3.Zero, Vector3.UnitZ, new Vector4(.1f, .2f, .3f, .4f), new Vector2(-.5f, 2)),
            new(new Vector3(2, 0, 0), Vector3.UnitY, new Vector4(.5f, .6f, .7f, .8f), Vector2.UnitX),
            new(new Vector3(0, 2, 0), Vector3.UnitX, Vector4.One, Vector2.UnitY)
        ];
        if (defect == "uv-motion")
        {
            vertices[0] = vertices[0] with { TextureWibble = new ModelTextureWibble() };
        }
        if (defect == "color-pulse")
        {
            vertices[0] = vertices[0] with { ColourPulseChannel = 1 };
        }
        if (defect == "packet-color")
        {
            vertices[0] = vertices[0] with { PsxPacketColor = Vector4.One };
        }
        return new ModelPrimitive
        {
            Name = "draw",
            MaterialIndex = material,
            Vertices = vertices,
            Indices = [0, 2, 1],
            SecondaryTexCoords = [Vector2.Zero, Vector2.One, new Vector2(2, 3)],
            Skin = defect == "skin" ? new ModelSkinBinding { SkeletonIndex = 0, Influences = [] } : null,
            MorphTargets = defect == "morph" ? [new ModelMorphTarget { Name = "moving", PositionDeltas = new Vector3[3] }] : null
        };
    }

    private sealed record UnknownMetadata() : NativeRenderMetadata("unsupported-prepared-effect");
}

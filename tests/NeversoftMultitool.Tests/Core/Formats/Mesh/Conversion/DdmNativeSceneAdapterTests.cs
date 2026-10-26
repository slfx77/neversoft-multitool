// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Core.Worlds;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Original source texture, stage, depth and composition contracts; these are not GPU parity claims.</summary>
public sealed class DdmNativeSceneAdapterTests
{
    /// <summary>Clockwise source front reverses only one-sided host filters; both-sided inspection is unchanged.</summary>
    /// <param name="hostFaces">The host-compensated stock-raster face request.</param>
    /// <param name="sourceFaces">The same request under the original opposite raster convention.</param>
    [Theory]
    [InlineData(InspectionTriangleFaces.Front, InspectionTriangleFaces.Back)]
    [InlineData(InspectionTriangleFaces.Back, InspectionTriangleFaces.Front)]
    [InlineData(InspectionTriangleFaces.Both, InspectionTriangleFaces.Both)]
    public void ClockwiseRasterPreservesInspectionFaceMeaning(InspectionTriangleFaces hostFaces,
        InspectionTriangleFaces sourceFaces)
    {
        Assert.Equal(sourceFaces, DdmNativeMaterial.SourceInspectionFaces(hostFaces));
    }

    /// <summary>Authored lower-level pixels remain independent of the base image.</summary>
    [Fact]
    public void OriginalMipPixelsRemainDistinctWithoutRegeneration()
    {
        var image = DdmNativeTexture.Decode("source", Dds(), TestContext.Current.CancellationToken);
        using var top = Image.Load<Rgba32>(image.CopyContent());
        var mip = Assert.Single(image.MipLevels);
        using var lower = Image.Load<Rgba32>(mip.CopyContent());
        Assert.Equal((4, 4), (top.Width, top.Height));
        Assert.Equal((2, 2), (lower.Width, lower.Height));
        Assert.Equal(new Rgba32(255, 0, 0, 255), top[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), lower[0, 0]);
    }

    /// <summary>The source detail stage saturates RGB while preserving the current alpha.</summary>
    [Fact]
    public void DetailModulatesColorTwiceWithoutChangingCurrentAlpha()
    {
        var result = DdmNativeMaterial.Evaluate(new Vector4(.5f, .25f, 1, .5f),
            new Vector4(.8f, .8f, .8f, .5f), new Vector4(.25f, .5f, 1, 0));
        Assert.Equal(new Vector4(.2f, .2f, 1, .25f), result);
    }

    /// <summary>Each original alpha state retains its exact test, blend and depth equations.</summary>
    /// <param name="alpha">Original source alpha state.</param>
    /// <param name="expected">Portable scheduling classification.</param>
    /// <param name="writes">Whether color drawing writes depth.</param>
    [Theory]
    [InlineData(1, SceneAlphaMode.Opaque, true)]
    [InlineData(2, SceneAlphaMode.Mask, true)]
    [InlineData(3, SceneAlphaMode.Blend, false)]
    [InlineData(4, SceneAlphaMode.Additive, false)]
    public void SourceAlphaStatesRetainEquationsAndDepth(int alpha, SceneAlphaMode expected, bool writes)
    {
        var mode = (DdmSourceAlphaMode)alpha;
        var document = Source(mode);
        Assert.True(DdmNativeSceneAdapter.TryAdapt(document, "original.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var material = Assert.Single(scene.Materials);
        var raster = DdmNativeMaterial.Read(scene, material).SourceRenderState();
        Assert.Equal(expected, material.AlphaMode);
        Assert.Equal(writes, raster.Depth!.Write);
        Assert.Equal(-6, raster.Depth.ConstantBias);
        Assert.Equal(-1.5, raster.Depth.SlopeBias);
        Assert.True(material.Unlit);
        Assert.Equal(Vector4.One, material.BaseColor);
        if (mode == DdmSourceAlphaMode.Cutout)
        {
            Assert.False(raster.AlphaTest!.Evaluate(149d / 255d));
            Assert.True(raster.AlphaTest.Evaluate(150d / 255d));
        }
        if (!writes)
        {
            var value = raster.Blend!.Evaluate(new Vector4(.8f, .4f, .2f, .5f), new Vector4(.2f));
            Assert.Equal(mode == DdmSourceAlphaMode.Additive ? .6f : .5f, value.X, 5);
        }
    }

    /// <summary>Composition-relative detail references survive rebasing and reject a substituted image.</summary>
    [Fact]
    public void DetailBindingSurvivesImageAndSamplerRebasingAndRejectsWrongContent()
    {
        Assert.True(DdmNativeSceneAdapter.TryAdapt(Source(DdmSourceAlphaMode.Opaque), "original.ddm", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var source = scene.Materials[0];
        var texture = source.Texture!.Value;
        var rebound = new SceneMaterial(source.Name, source.BaseColor,
            new SceneTextureBinding(texture.ImageIndex + 1, texture.SamplerIndex + 1), source.AlphaMode,
            source.AlphaCutoff, source.DoubleSided, source.Unlit, source.ExtrasJson) { RenderState = source.RenderState };
        var composed = new SharedDocument("DDM", "rebound", scene.Scenes, scene.Nodes, scene.Meshes,
            [rebound], new[] { scene.Images[0] }.Concat(scene.Images),
            new[] { new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat) }.Concat(scene.Samplers));
        var program = DdmNativeMaterial.Read(composed, rebound);
        Assert.Equal(2, program.Detail!.Value.ImageIndex);
        Assert.Equal(SceneTextureWrap.ClampToEdge, composed.Samplers[rebound.Texture!.Value.SamplerIndex].WrapU);
        var detailSampler = composed.Samplers[program.Detail.Value.SamplerIndex];
        Assert.Equal(SceneTextureWrap.Repeat, detailSampler.WrapU);
        Assert.Equal(SceneTextureFilter.LinearMipmapLinear, detailSampler.MinFilter);
        Assert.Equal(0, program.DetailScale); // Zero is a legal constant detail coordinate, not a disabled stage.
        var wrong = new SharedDocument("DDM", "wrong", composed.Scenes, composed.Nodes, composed.Meshes,
            composed.Materials, [composed.Images[0], composed.Images[1], composed.Images[1]], composed.Samplers);
        Assert.Throws<InvalidDataException>(() => DdmNativeMaterial.Read(wrong, rebound));
    }

    /// <summary>The original Warehouse's 202-mesh/416-material dimensions compose without quadratic metadata copies.</summary>
    [Fact]
    public async Task WarehouseSizedWorldCompactsResourcesAndRetainsGeometryAndPlacements()
    {
        var token = TestContext.Current.CancellationToken;
        var original = DdmWorldTestFixture.Placed();
        var triangle = original.Meshes[0].Primitives[0];
        original.Meshes.Clear();
        original.Materials.Clear();
        original.Nodes.Clear();
        original.Scenes.Clear();
        for (var index = 0; index < 202; index++)
        {
            var mesh = new ModelMesh { Name = $"mesh-{index}" };
            for (var split = 0; split < (index < 12 ? 3 : 2); split++)
            {
                var materialIndex = original.Materials.Count;
                var material = new RenderMaterial { Name = $"material-{materialIndex}" };
                material.NativeMetadata.Add(new DdmBlendRenderMetadata(0, 0, "No_Texture_Map", 255, 255, 255, 255)
                {
                    SourceAlphaMode = DdmSourceAlphaMode.Opaque,
                    SourceSphereRadius = 3
                });
                original.Materials.Add(material);
                mesh.Primitives.Add(Rebind(triangle, materialIndex));
            }
            original.Meshes.Add(mesh);
            original.Nodes.Add(new ModelNode
            {
                Name = mesh.Name,
                MeshIndex = index,
                Transform = Matrix4x4.CreateTranslation(index * 3, 0, 0)
            });
        }
        original.Nodes.Add(new ModelNode
        {
            Name = "repeated",
            MeshIndex = 201,
            Transform = Matrix4x4.CreateRotationY(.5f) * Matrix4x4.CreateTranslation(-10, 2, 7)
        });
        var scene = new ModelScene { Name = "warehouse-sized" };
        scene.RootNodeIndices.AddRange(Enumerable.Range(0, original.Nodes.Count));
        original.Scenes.Add(scene);
        var transforms = original.Nodes.Select(static node => node.Transform).ToArray();
        var owner = new DdmWorldTestOwner();
        Assert.True(DdmWorldDocumentSource.TryCreateSourceNative(original, "warehouse-sized.ddm", 1, owner,
            out var created, out var reason, cancellationToken: token), reason);
        await using var source = created;
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(source.DefaultEntry, token));

        var composed = await source.ComposeDefaultSceneAsync(token);

        Assert.Equal(202, composed.Meshes.Count);
        Assert.Equal(416, composed.Materials.Count);
        Assert.Empty(composed.Images);
        Assert.Empty(composed.Samplers);
        Assert.Equal(transforms, presentation.Document.Instances.Select(static instance => instance.Transform));
        Assert.Equal(transforms, original.Nodes.Select(static node => node.Transform));
        for (var index = 0; index < composed.Meshes.Count; index++)
        {
            var mesh = composed.Meshes[index];
            for (var split = 0; split < mesh.Primitives.Count; split++)
            {
                var before = source.Scene.Meshes[index].Primitives[split];
                var after = mesh.Primitives[split];
                Assert.Same(before.Vertices, after.Vertices);
                Assert.Same(before.Indices, after.Indices);
                Assert.Equal(source.Scene.Materials[before.MaterialIndex!.Value].ExtrasJson,
                    composed.Materials[after.MaterialIndex!.Value].ExtrasJson);
            }
        }
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(composed, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(composed.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        Assert.Equal(418, pose.Instances.Count);
        Assert.Equal(201, pose.Instances[^1].MeshIndex);
        Assert.Equal(transforms[^1], pose.WorldMatrices.Span[pose.Instances[^1].NodeIndex]);
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>Local resource order preserves shared original images and exact native offsets through world composition.</summary>
    [Fact]
    public async Task WorldResourceSubsetPreservesBaseDetailSamplersAndNativeState()
    {
        var token = TestContext.Current.CancellationToken;
        var original = Source(DdmSourceAlphaMode.Opaque);
        var triangle = original.Meshes[0].Primitives[0];
        var firstState = Assert.Single(original.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>());
        var otherDds = Dds();
        BinaryPrimitives.WriteUInt16LittleEndian(otherDds.AsSpan(128), 0xFFFF);
        var other = new RenderMaterial { Name = "other" };
        other.NativeMetadata.Add(firstState with
        {
            TextureName = "other",
            OriginalTextureDds = otherDds,
            SourceAlphaMode = DdmSourceAlphaMode.AlphaBlend,
            SourceSphereCenter = new Vector3(7, 8, 9),
            SourceSphereRadius = 30,
            TextureState = firstState.TextureState! with
            {
                Flags = 0x280,
                DetailUvScale = 2.5f
            }
        });
        original.Materials.Add(other);
        original.Meshes[0].Primitives.Clear();
        original.Meshes[0].Primitives.AddRange([Rebind(triangle, 1), Rebind(triangle, 0), Rebind(triangle, 1)]);
        var second = new ModelMesh { Name = "second" };
        second.Primitives.Add(Rebind(triangle, 0));
        original.Meshes.Add(second);
        original.Nodes.Add(new ModelNode
        {
            Name = "second",
            MeshIndex = 1,
            Transform = Matrix4x4.CreateTranslation(20, 0, 0)
        });
        original.Scenes[0].RootNodeIndices.Add(original.Nodes.Count - 1);
        var owner = new DdmWorldTestOwner();
        Assert.True(DdmWorldDocumentSource.TryCreateSourceNative(original, "detail.ddm", 2, owner,
            out var created, out var reason, cancellationToken: token), reason);
        await using var source = created;
        var sourceExtras = source.Scene.Materials.Select(static material => material.ExtrasJson).ToArray();
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(source.DefaultEntry, token));
        var model = Assert.IsType<SharedDocument>(await source.LoadModelAsync(presentation.Document.Instances[0].ModelKey, token));
        Assert.Same(model, await source.LoadModelAsync(presentation.Document.Instances[1].ModelKey, token));
        Assert.Equal(new[] { 0, 1, 0 }, model.Meshes[0].Primitives.Select(static primitive => primitive.MaterialIndex!.Value));
        Assert.Equal(2, model.Materials.Count);
        Assert.Equal(3, model.Images.Count);
        Assert.Equal(2, model.Samplers.Count);
        Assert.Same(source.Scene.Images[2], model.Images[0]);
        Assert.Same(source.Scene.Images[1], model.Images[1]);
        Assert.Same(source.Scene.Images[0], model.Images[2]);
        var first = DdmNativeMaterial.Read(model, model.Materials[0]);
        var next = DdmNativeMaterial.Read(model, model.Materials[1]);
        Assert.Equal(new SceneTextureBinding(0, 0), model.Materials[0].Texture);
        Assert.Equal(new SceneTextureBinding(2, 1), model.Materials[1].Texture);
        Assert.Equal(new SceneTextureBinding(1, 0), first.Detail);
        Assert.Equal(first.Detail, next.Detail);
        Assert.Equal(source.Scene.Samplers[1], model.Samplers[0]);
        Assert.Equal(source.Scene.Samplers[0], model.Samplers[1]);
        Assert.Equal(2.5f, first.DetailScale);
        Assert.Equal(0, next.DetailScale);
        Assert.Equal(new Vector3(-7, -8, 9), first.SphereCenter);
        Assert.Equal(30, first.SphereRadius);
        Assert.Equal(DdmSourceAlphaMode.AlphaBlend, first.Alpha);
        Assert.True(next.PolygonOffset);

        var composed = await source.ComposeDefaultSceneAsync(token);

        Assert.Equal(2, composed.Meshes.Count);
        Assert.Equal(3, composed.Materials.Count);
        Assert.Equal(5, composed.Images.Count);
        Assert.Equal(4, composed.Samplers.Count);
        var rebound = DdmNativeMaterial.Read(composed, composed.Materials[2]);
        Assert.Equal(new SceneTextureBinding(3, 2), composed.Materials[2].Texture);
        Assert.Equal(new SceneTextureBinding(4, 3), rebound.Detail);
        Assert.Equal(sourceExtras, source.Scene.Materials.Select(static material => material.ExtrasJson));
        for (var index = 0; index < model.Meshes[0].Primitives.Count; index++)
        {
            Assert.Same(source.Scene.Meshes[0].Primitives[index].Vertices, model.Meshes[0].Primitives[index].Vertices);
            Assert.Same(model.Meshes[0].Primitives[index].Vertices, composed.Meshes[0].Primitives[index].Vertices);
            Assert.Same(source.Scene.Meshes[0].Primitives[index].Indices, model.Meshes[0].Primitives[index].Indices);
        }
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>The background retains every split and original export anchor while native placement is camera-relative.</summary>
    [Fact]
    public async Task SingleAuthoredBackgroundSurvivesCompactWorldCompositionWithoutChangingWorldBounds()
    {
        var token = TestContext.Current.CancellationToken;
        var original = BackgroundSource();
        var anchor = original.Nodes[^1].Transform;
        var owner = new DdmWorldTestOwner();
        Assert.True(DdmWorldDocumentSource.TryCreateSourceNative(original, "vans.ddm", 3, owner,
            out var source, out var reason, cancellationToken: token), reason);
        await using var retained = source;
        var presentation = Assert.IsType<WorldScenePresentation>(await source.LoadSceneAsync(source.DefaultEntry, token));
        var composed = await source.ComposeDefaultSceneAsync(token);
        var sky = Assert.Single(composed.Nodes, static node => node.Presentation?.IsSky == true);
        Assert.Equal(Matrix4x4.Identity, sky.LocalTransform);
        Assert.Equal(anchor, original.Nodes[^1].Transform);
        var splits = composed.Meshes[sky.MeshIndex!.Value].Primitives;
        Assert.Equal(6, splits.Count);
        Assert.Single(splits, primitive => composed.Materials[primitive.MaterialIndex!.Value].AlphaMode == SceneAlphaMode.Mask);
        Assert.Equal(5, splits.Count(primitive => composed.Materials[primitive.MaterialIndex!.Value].AlphaMode == SceneAlphaMode.Blend));
        var expected = original.Nodes.Take(2).SelectMany(node => original.Meshes[0].Primitives[0].Vertices
            .Select(vertex => Vector3.Transform(vertex.Position, node.Transform))).ToArray();
        Assert.Equal(expected.Aggregate(Vector3.Min), presentation.Document.Bounds.Minimum);
        Assert.Equal(expected.Aggregate(Vector3.Max), presentation.Document.Bounds.Maximum);
        var color = DdmNativeSceneAdapter.Background(composed)!.Value;
        Assert.InRange(color.X, 0.21585f, 0.21587f);
        Assert.Equal(color.X, color.Y);
        Assert.InRange(color.Z, 0.30497f, 0.30499f);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(composed, useSourceCoordinates: true);
        var pose = evaluator.CreateWorkspace(composed.DefaultSceneIndex);
        evaluator.EvaluateRest(pose);
        var skyIndex = composed.Nodes.ToList().IndexOf(sky);
        Assert.Equal(Matrix4x4.Identity, pose.WorldMatrices.Span[skyIndex]);
        var presented = ScenePresentationWorkspace.CreateForPose(pose, cancellationToken: token);
        presented.Update(pose, new CameraFrame(CameraPose.LookAt(new Vector3(0, 0, -5), Vector3.Zero, Vector3.UnitY),
            CameraLens.Orthographic(2, .01f, 100), 1), token);
        Assert.True(presented.IsSky(skyIndex));
        Assert.Equal(2, pose.Instances.Count(instance => !presented.IsSky(instance.NodeIndex)));
        var capture = Assert.IsType<MeshNativePngCapturePlanResult>(MeshNativePngCapturePlan.Create(pose, presented, 512, -90, 0, token));
        Assert.True(DdmWorldDocumentSource.TryCreateSourceNative(Source(DdmSourceAlphaMode.AlphaBlend), "world-only.ddm", 4,
            new DdmWorldTestOwner(), out var worldSource, out reason, cancellationToken: token), reason);
        await using var worldRetained = worldSource;
        var worldDocument = await worldSource.ComposeDefaultSceneAsync(token);
        var worldEvaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(worldDocument, useSourceCoordinates: true);
        var worldPose = worldEvaluator.CreateWorkspace(worldDocument.DefaultSceneIndex);
        worldEvaluator.EvaluateRest(worldPose);
        var worldPresentation = ScenePresentationWorkspace.CreateForPose(worldPose, cancellationToken: token);
        worldPresentation.Update(worldPose, null, token);
        var worldCapture = Assert.IsType<MeshNativePngCapturePlanResult>(MeshNativePngCapturePlan.Create(worldPose, worldPresentation, 512, -90, 0, token));
        Assert.Equal((worldCapture.Width, worldCapture.Height), (capture.Width, capture.Height));
        Assert.Equal(worldCapture.Camera.ViewProjection, capture.Camera.ViewProjection);
        Assert.Equal(0, owner.Attempts);
    }

    /// <summary>Incomplete sky joins and multiple layers remain explicit refusals rather than partial scenery.</summary>
    /// <param name="defect">A distinct unsupported authored background configuration.</param>
    [Theory]
    [InlineData("mixed")]
    [InlineData("duplicate")]
    [InlineData("rank")]
    [InlineData("color")]
    [InlineData("placement")]
    [InlineData("child")]
    [InlineData("parent")]
    [InlineData("second-layer")]
    public void IncompleteBackgroundsAreRefused(string defect)
    {
        var source = BackgroundSource();
        var sky = source.Meshes[^1];
        switch (defect)
        {
            case "mixed": sky.Primitives[0].NativeMetadata.Clear(); break;
            case "duplicate": sky.Primitives[0].NativeMetadata.Add(new PsxSkyRenderMetadata(0x808096)); break;
            case "rank":
            case "color":
                sky.Primitives[0].NativeMetadata.Clear();
                sky.Primitives[0].NativeMetadata.Add(new PsxSkyRenderMetadata(defect == "color" ? 0x123456u : 0x808096u,
                    defect == "rank" ? 1 : 0));
                break;
            case "placement": source.Nodes.Add(source.Nodes[^1]); break;
            case "child": source.Nodes[^1].ChildNodeIndices.Add(0); break;
            case "parent": source.Nodes[0].ChildNodeIndices.Add(source.Nodes.Count - 1); break;
            case "second-layer": source.Meshes.Add(sky); break;
        }
        Assert.False(DdmNativeSceneAdapter.TryAdapt(source, "vans.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.NotNull(reason);
    }

    /// <summary>Display names cannot mark a normal mesh as sky or erase a non-mesh parent transform.</summary>
    [Fact]
    public void SkyNamesAloneDoNotChangeNativeGeometry()
    {
        var source = Source(DdmSourceAlphaMode.Opaque);
        source.Nodes[0] = new ModelNode { Name = "sky__ordinary", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(3, 4, 5) };
        source.Nodes.Add(new ModelNode { Name = "parent", Transform = Matrix4x4.CreateTranslation(7, 8, 9) });
        Assert.True(DdmNativeSceneAdapter.TryAdapt(source, "ordinary.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.All(scene.Nodes, static node => Assert.Null(node.Presentation));
        Assert.Equal(source.Nodes[0].Transform, scene.Nodes[0].LocalTransform);
        Assert.Equal(source.Nodes[^1].Transform, scene.Nodes[^1].LocalTransform);
    }

    private static SourceDocument BackgroundSource()
    {
        var source = Source(DdmSourceAlphaMode.AlphaBlend);
        var mask = new RenderMaterial { Name = "cutout" };
        mask.NativeMetadata.Add(Assert.Single(source.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>()) with
            { SourceAlphaMode = DdmSourceAlphaMode.Cutout });
        source.Materials.Add(mask);
        var sky = new ModelMesh { Name = "opaque-name-does-not-classify" };
        for (var index = 0; index < 6; index++)
        {
            var primitive = Rebind(source.Meshes[0].Primitives[0], index == 0 ? 1 : 0);
            primitive.NativeMetadata.Add(new PsxSkyRenderMetadata(0x808096));
            sky.Primitives.Add(primitive);
        }
        source.Meshes.Add(sky);
        source.Nodes.Add(new ModelNode { Name = "background", MeshIndex = source.Meshes.Count - 1,
            Transform = Matrix4x4.CreateTranslation(100000, 200000, 300000) });
        source.Scenes[0].RootNodeIndices.Add(source.Nodes.Count - 1);
        source.NativeMetadata.Add(new PsxSkyBackdropMetadata(0x808096));
        return source;
    }

    /// <summary>Normal-startup AA equality is explicit and cannot be reused as an alternate runtime profile.</summary>
    [Fact]
    public void AntialiasOverrideRequiresTheOriginalNormalStartupProfile()
    {
        var source = Source(DdmSourceAlphaMode.Opaque);
        var state = Assert.Single(source.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>());
        var textureState = state.TextureState!;
        source.Materials[0].NativeMetadata.Clear();
        source.Materials[0].NativeMetadata.Add(state with
        {
            TextureState = textureState with { Flags = textureState.Flags | 0x2000u }
        });
        Assert.True(DdmNativeSceneAdapter.TryAdapt(source, "original.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var material = scene.Materials[0];
        Assert.True(JsonNode.Parse(material.ExtrasJson!)!["ddmNative"]!["antialiasOverride"]!.GetValue<bool>());
        var changed = new SceneMaterial(material.Name, material.BaseColor, material.Texture, material.AlphaMode,
            material.AlphaCutoff, material.DoubleSided, material.Unlit,
            material.ExtrasJson!.Replace("thps2x-normal-startup", "alternate-runtime", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => DdmNativeMaterial.Read(scene, changed));
    }

    /// <summary>Unknown texture programs keep the complete map explicitly unadmitted.</summary>
    /// <param name="flag">Unsupported original companion flag.</param>
    [Theory]
    [InlineData(0x400u)]
    [InlineData(0x800u)]
    [InlineData(0x1000u)]
    [InlineData(0x4000u)]
    public void UnimplementedTextureProgramsAreNeverDiscarded(uint flag)
    {
        var state = new DdmBlendRenderMetadata(0, 0, "No_Texture_Map", 255, 255, 255, 255)
        {
            SourceAlphaMode = DdmSourceAlphaMode.Opaque, TextureState = new DdmTextureSourceState(flag, null, null, null)
        };
        Assert.NotNull(DdmNativeSceneAdapter.Unsupported(state));
    }

    /// <summary>Creates a parser primitive with another exact material while retaining fixture geometry values.</summary>
    /// <param name="source">The fixture triangle.</param>
    /// <param name="material">The original material ordinal.</param>
    /// <returns>A new source primitive for adapter admission.</returns>
    private static ModelPrimitive Rebind(ModelPrimitive source, int material) => new()
    {
        Name = source.Name,
        MaterialIndex = material,
        Vertices = source.Vertices,
        Indices = source.Indices
    };

    private static SourceDocument Source(DdmSourceAlphaMode mode)
    {
        var source = DdmWorldTestFixture.Placed();
        var basis = Dds();
        var detail = Dds();
        BinaryPrimitives.WriteUInt16LittleEndian(detail.AsSpan(128), 0x001F);
        source.Materials[0].NativeMetadata.Clear();
        source.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(2, 7, "base", 1, 2, 3, 4)
        {
            SourceAlphaMode = mode, OriginalTextureDds = basis,
            TextureState = new DdmTextureSourceState(0x212, 0, 0, "detail") { DetailDds = detail },
            SourceSphereCenter = new Vector3(3, 4, 5), SourceSphereRadius = 20
        });
        return source;
    }

    private static byte[] Dds()
    {
        var bytes = new byte[144];
        "DDS "u8.CopyTo(bytes);
        Write(4, 124); Write(8, 0xA1007); Write(12, 4); Write(16, 4); Write(20, 8); Write(28, 2);
        Write(76, 32); Write(80, 4); Write(84, 0x31545844); Write(108, 0x401008);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(128), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(136), 0x07E0);
        return bytes;
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}

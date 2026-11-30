// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixSkaterModelTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private static readonly string[] ArtOnlyActors = ["Surfer Dude", "DJ Skater", "Voltraman"];

    [CorpusTheory]
    [InlineData(false, "hawk")]
    [InlineData(true, "benfranklin")]
    public void SelectedProAndSecretOutfitsUseTheirOriginalSkinsAndMovingHead(bool packed, string id)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original Remix PSP samples unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var wad = Path.Combine(install, "PSP_GAME", "USRDIR", "datap.wad");
        Assert.SkipUnless(File.Exists(wad), "The original Remix PSP data is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var owner = PspRemixSkaterPortraits.FindOwner(packed ? wad : install);
        Assert.NotNull(owner);
        var actors = PspRemixSkaterPortraits.ReadOwner(owner, token);
        Assert.Equal(ArtOnlyActors, actors.Where(actor => actor.Model is null)
            .Select(actor => actor.Name));
        Assert.Equal(18, actors.Count(actor => actor.Model is not null));
        var selected = Assert.Single(actors, actor => actor.Id == id);
        Assert.Equal(owner, selected.Model?.Owner);
        var document = PspRemixSkaterModel.Build(selected, token);
        Assert.Equal(selected.Name, document.Name);
        Assert.Equal(50, Assert.Single(document.Skeletons).Bones.Count);
        Assert.True(document.PreserveVertexNormals);
        Assert.Contains(document.Meshes, mesh => mesh.Name.StartsWith("board__", StringComparison.Ordinal));
        Assert.Contains(document.Meshes, mesh => mesh.Name.StartsWith("body__", StringComparison.Ordinal));
        Assert.Contains(document.Materials.SelectMany(material => material.NativeMetadata),
            metadata => metadata is PspGeMaterialRenderMetadata { BaseTextureBound: true });
        Assert.Contains(document.Textures, texture => texture.NativePspMipLevels is { Count: > 1 });
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, owner, out var scene, out var reason, token), reason);
        Assert.Equal("THUG2 Remix PSP skater", scene.SourceFormat);
        if (id == "hawk")
        {
            AssertTonyHeadTexel(document);
            Assert.Contains(scene.Meshes.SelectMany(mesh => mesh.Primitives), primitive => primitive.MaterialIndex is { } index &&
                scene.Materials[index].RenderState?.BackFaceLighting == SceneBackFaceLighting.AuthoredNormal);
            // The original body draw pairs source-over blending with a full-mask GEQUAL test at 2/255.
            const string testedMaterial = "body__mat_50535019";
            var tested = Assert.Single(scene.Materials, material => material.Name == testedMaterial);
            Assert.Contains(scene.Meshes.SelectMany(mesh => mesh.Primitives), primitive => primitive.MaterialIndex is { } index &&
                scene.Materials[index].Name == testedMaterial);
            Assert.Equal(SceneAlphaMode.Blend, tested.AlphaMode);
            Assert.Equal(2f / 255f, tested.BlendAlphaCutoff);
        }
        foreach (var primitive in scene.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            var index = Assert.IsType<int>(primitive.MaterialIndex);
            var source = document.Materials[index];
            var authored = source.DoubleSided && source.NativeMetadata is
                [PspGeMaterialRenderMetadata { HasAuthoredNormals: true, State.CullEnable: 0 }];
            Assert.Equal(authored ? SceneBackFaceLighting.AuthoredNormal : (SceneBackFaceLighting?)null,
                scene.Materials[index].RenderState?.BackFaceLighting);
        }
        Assert.DoesNotContain(scene.Meshes, mesh => mesh.Name.StartsWith("board__", StringComparison.Ordinal));
        Assert.Equal("Ped_M_Idle1", Assert.Single(scene.Animations).Name);
        var evaluator = XbxShopSkaterSceneAdapter.KeepsAuthoredBackFaceNormals(scene)
            ? ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token)
            : new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        var head = scene.Skins[0].JointNodeIndices[XbxShopSkaterSceneAdapter.Thug2HeadJoint];
        evaluator.EvaluateClip(pose, 0, 0, token);
        var initial = pose.WorldMatrices.Span[head];
        evaluator.EvaluateClip(pose, 0, .5f, token);
        Assert.NotEqual(initial, pose.WorldMatrices.Span[head]);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));
        Assert.InRange(frame.Lens.VerticalExtent, 0.1f, (bounds.Maximum.Y - bounds.Minimum.Y) * 0.6f);
    }

    private static void AssertTonyHeadTexel(NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument document)
    {
        // Head joint 28, original signed position (42, 7, 1023) in skater_hawk.skin.psp.
        // GE words (32850, 32822) with scale 128 and offset -128 land at this texel center.
        var position = new Vector3(42, 1023, -7) / 16f;
        var (material, uv) = Assert.Single(document.Meshes.SelectMany(mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.Vertices.Where(vertex => vertex.Position == position)
                .Select(vertex => (primitive.MaterialIndex, vertex.TexCoord))).Distinct());
        Assert.Equal(new Vector2(20.5f, 13.5f) / 64f, uv);
        var imageIndex = Assert.IsType<int>(document.Materials[material].TextureIndex);
        using var image = Image.Load<Rgba32>(document.Textures[imageIndex].PngBytes!);
        Assert.Equal((64, 64), (image.Width, image.Height));
        Assert.Equal(new Rgba32(218, 151, 116), image[(int)(image.Width * uv.X), (int)(image.Height * uv.Y)]);
    }
}

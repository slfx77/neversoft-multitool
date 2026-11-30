// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixSkaterModelTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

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
        Assert.Equal(new[] { "Surfer Dude", "DJ Skater", "Voltraman" }, actors.Where(actor => actor.Model is null)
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
        Assert.DoesNotContain(scene.Meshes, mesh => mesh.Name.StartsWith("board__", StringComparison.Ordinal));
        Assert.Equal("Ped_M_Idle1", Assert.Single(scene.Animations).Name);
        var evaluator = new ScenePoseEvaluator(scene, token);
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
}

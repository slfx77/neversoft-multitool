// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8SkaterModelTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TonyDisplaysHisTexturedBodyAndAuthoredDefaultActionAtFrameZero(bool xbox360)
    {
        var token = TestContext.Current.CancellationToken;
        var actor = Entry("Tony Hawk", xbox360, token);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Skin,
            FileName = actor.Skin.EntryName,
            OutputStem = actor.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            P8Skater = actor,
            CancellationToken = token
        });
        var source = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        var profile = xbox360 ? XbxNativeSkinProfile.LaterXen : XbxNativeSkinProfile.LaterPs3;
        Assert.Equal(profile, source.Scene.NativeSkinProfile);
        Assert.Equal(7828, document.TriangleCount);
        Assert.Equal(13, document.Meshes.Sum(mesh => mesh.Primitives.Count));
        Assert.Equal(6, document.Textures.Count);
        var rig = Assert.Single(document.Skeletons);
        Assert.Equal(101, rig.Bones.Count);
        Assert.Equal(0xDDEC28AFu, rig.Bones[P8SkaterModel.HeadJoint].NativeChecksum);
        var metadata = Assert.Single(document.NativeMetadata.OfType<P8SkaterMetadata>());
        Assert.Equal(profile, metadata.Profile);
        Assert.Equal(xbox360 ? "p8_xen_skater" : "p8_ps3_skater", metadata.Kind);
        Assert.Equal("PedM_Idle00_xx", metadata.IdleName, ignoreCase: true);
        Assert.Equal(metadata.IdleName, Assert.Single(document.Animations).Name);
        Assert.Equal(5.3333335f, metadata.IdleDurationSeconds, 5);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, actor.Skin.DisplayName, out var scene, out var reason, token), reason);
        Assert.Equal(xbox360 ? XbxShopSkaterSceneAdapter.P8XenFormat : XbxShopSkaterSceneAdapter.P8Ps3Format, scene.SourceFormat);
        Assert.Equal(6, scene.Images.Count);
        Assert.Equal(13, scene.Meshes.Sum(mesh => mesh.Primitives.Count));
        AssertPoseAndFraming(scene, token);
    }

    [CorpusFact]
    public void NyjahKeepsHisOwnBodyAndAuthoredAppearanceScale()
    {
        var token = TestContext.Current.CancellationToken;
        var actor = Entry("Nyjah Huston", false, token);
        Assert.Equal(new Vector3(.77f), actor.Scale);
        var document = P8SkaterModel.Build(actor, token);
        Assert.Equal(Matrix4x4.CreateScale(actor.Scale), Assert.Single(document.Skeletons).RootTransform);
        Assert.Equal(actor.DisplayName, document.Name);
        Assert.Equal(actor.IdleName, Assert.Single(document.Animations).Name);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, actor.Skin.DisplayName, out var scene, out var reason, token), reason);
        var skin = Assert.Single(scene.Skins);
        Assert.Equal(Matrix4x4.CreateScale(actor.Scale), scene.Nodes[skin.SkeletonRootNodeIndex!.Value].LocalTransform);
    }

    [CorpusFact]
    public void XboxBodyRejectsPlayStationRigAndActionInputs()
    {
        var token = TestContext.Current.CancellationToken;
        var xen = Entry("Tony Hawk", true, token);
        var ps3 = Entry("Tony Hawk", false, token);
        Assert.Throws<InvalidDataException>(() => P8SkaterModel.Build(xen with { AnimationSkeleton = ps3.AnimationSkeleton }, token));
        Assert.Throws<InvalidDataException>(() => P8SkaterModel.Build(xen with { Idle = ps3.Idle }, token));
    }

    private P8SkaterCatalog.Entry Entry(string name, bool xbox360, CancellationToken token)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var build = xbox360 ? "Tony Hawk's Project 8 (2006-11-7, X360 - Final)" : "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir!, build);
        Assert.SkipWhen(!Directory.Exists(install), $"Project 8 install unavailable: {build}");
        var catalog = P8SkaterCatalog.Find(install, token);
        Assert.NotNull(catalog);
        var entry = catalog.FindEntry(name);
        Assert.NotNull(entry);
        return entry;
    }

    private static void AssertPoseAndFraming(SharedDocument scene, CancellationToken token)
    {
        var evaluator = new ScenePoseEvaluator(scene, token);
        var rest = evaluator.CreateWorkspace(0, token);
        var posed = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(rest, token);
        evaluator.EvaluateClip(posed, 0, 0, token);
        var greatestMovement = 0f;
        for (var i = 0; i < posed.Instances.Count; i++)
        {
            var bindPositions = rest.GetWorldPositions(i).Span;
            var positions = posed.GetWorldPositions(i).Span;
            var instance = posed.Instances[i];
            foreach (var index in scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex].Indices)
            {
                greatestMovement = MathF.Max(greatestMovement, Vector3.Distance(bindPositions[index], positions[index]));
            }
        }
        Assert.True(greatestMovement > .1f);
        var bounds = ScenePoseBounds.Measure(posed, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(posed, bounds, 1, out var frame, token));
        Assert.True(frame.Lens.VerticalExtent < (bounds.Maximum.Y - bounds.Minimum.Y) * .6f);
        var headForward = Vector3.TransformNormal(Vector3.UnitZ, posed.GetSkinMatrices(0).Span[P8SkaterModel.HeadJoint]);
        Assert.InRange(Vector3.Dot(-frame.Pose.Forward, Vector3.Normalize(headForward)), .9f, 1f);
        Assert.Equal(SkaterPortraitCamera.FacingAzimuth(headForward), XbxShopSkaterPortrait.FacingAzimuth(posed));
    }
}

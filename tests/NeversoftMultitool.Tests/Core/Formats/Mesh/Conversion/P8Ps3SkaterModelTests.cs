// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3SkaterModelTests(TestPaths paths)
{
    [CorpusFact]
    public void TonyDisplaysHisTexturedBodyAndAuthoredDefaultActionAtFrameZero()
    {
        var token = TestContext.Current.CancellationToken;
        var actor = Entry("Tony Hawk", token);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Skin,
            FileName = actor.Skin.EntryName,
            OutputStem = actor.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            P8Ps3Skater = actor,
            CancellationToken = token
        });
        var source = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.Equal(XbxNativeSkinProfile.LaterPs3, source.Scene.NativeSkinProfile);
        Assert.Equal(7828, document.TriangleCount);
        Assert.Equal(13, document.Meshes.Sum(mesh => mesh.Primitives.Count));
        Assert.Equal(6, document.Textures.Count);
        var rig = Assert.Single(document.Skeletons);
        Assert.Equal(101, rig.Bones.Count);
        Assert.Equal(0xDDEC28AFu, rig.Bones[P8Ps3SkaterModel.HeadJoint].NativeChecksum);
        var metadata = Assert.Single(document.NativeMetadata.OfType<P8Ps3SkaterMetadata>());
        Assert.Equal("PedM_Idle00_xx", metadata.IdleName, ignoreCase: true);
        Assert.Equal(metadata.IdleName, Assert.Single(document.Animations).Name);
        Assert.Equal(5.3333335f, metadata.IdleDurationSeconds, 5);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, actor.Skin.DisplayName, out var scene, out var reason, token), reason);
        Assert.Equal(XbxShopSkaterSceneAdapter.P8Ps3Format, scene.SourceFormat);
        Assert.Equal(6, scene.Images.Count);
        Assert.Equal(13, scene.Meshes.Sum(mesh => mesh.Primitives.Count));
        AssertPoseAndFraming(scene, token);
    }

    [CorpusFact]
    public void NyjahKeepsHisOwnBodyAndAuthoredAppearanceScale()
    {
        var token = TestContext.Current.CancellationToken;
        var actor = Entry("Nyjah Huston", token);
        Assert.Equal(new Vector3(.77f), actor.Scale);
        var document = P8Ps3SkaterModel.Build(actor, token);
        Assert.Equal(Matrix4x4.CreateScale(actor.Scale), Assert.Single(document.Skeletons).RootTransform);
        Assert.Equal(actor.DisplayName, document.Name);
        Assert.Equal(actor.IdleName, Assert.Single(document.Animations).Name);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, actor.Skin.DisplayName, out var scene, out var reason, token), reason);
        var skin = Assert.Single(scene.Skins);
        Assert.Equal(Matrix4x4.CreateScale(actor.Scale), scene.Nodes[skin.SkeletonRootNodeIndex!.Value].LocalTransform);
    }

    private P8Ps3SkaterCatalog.Entry Entry(string name, CancellationToken token)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)");
        Assert.SkipWhen(P8Ps3SkaterCatalog.FindProfilePath(install, token) is null, "Project 8 PS3 install unavailable.");
        var catalog = P8Ps3SkaterCatalog.Find(install, token);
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
        var headForward = Vector3.TransformNormal(Vector3.UnitZ, posed.GetSkinMatrices(0).Span[P8Ps3SkaterModel.HeadJoint]);
        Assert.InRange(Vector3.Dot(-frame.Pose.Forward, Vector3.Normalize(headForward)), .9f, 1f);
        Assert.Equal(SkaterPortraitCamera.FacingAzimuth(headForward), XbxShopSkaterPortrait.FacingAzimuth(posed));
    }
}

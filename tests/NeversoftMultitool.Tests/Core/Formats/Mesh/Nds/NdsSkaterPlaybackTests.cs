using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsSkaterPlaybackTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(66, 88, 0, "Skater selection")]
    [InlineData(7, 57, 1, "Sk8land clip 7")]
    public async Task NativeSeekMatchesBodyAndBoardDisplayListsAtOriginalSamples(int index, int frames,
        int fragmentToonDraws, string actionName)
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "American Sk8land USA cartridge unavailable");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var players = NdsSkaterCatalog.ReadCartridge(Assert.IsType<ArchiveAssetBackend>(owner.BorrowArchive()), owner, token);
        var actor = Assert.Single(players, player => player.Matches("hawk"));
        var model = index == actor.PoseClipIndex
            ? NdsSkaterModel.BuildSelectionPose(actor, token, preparePlayback: true)
            : NdsSkaterModel.BuildActionPreview(actor, index, token);
        var native = Assert.IsType<NdsSkaterNativeSource>(model.NativeSource);
        var clip = Assert.IsType<NdsSkaterSelectionClip>(native.SelectionClip);
        Assert.True(NdsStaticSceneAdapter.TryAdaptSkater(model, path, out var opening, out var reason, token), reason);
        var scene = clip.CreateScene(opening, native, token);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        Assert.Equal([18, 4], scene.Skins.Select(skin => skin.JointNodeIndices.Count));
        var animation = Assert.Single(scene.Animations);
        Assert.Equal(actionName, animation.Name);
        Assert.Equal(22, animation.MatrixTracks.Count);
        Assert.Equal(frames, clip.Frames);
        Assert.Equal(fragmentToonDraws, Enumerable.Range(0, scene.Meshes.Count).Count(clip.UsesFragmentToon));
        var lights = NdsSkaterModel.ReadSelectionLights(actor.Source, token);
        foreach (var frame in new[] { 0, 1, (frames - 1) / 2, frames - 1 })
        {
            var time = clip.Times[frame];
            Assert.Equal(frame, clip.FrameAt(time));
            if (frame > 0) Assert.Equal(frame - 1, clip.FrameAt(float.BitDecrement(time)));
            evaluator.EvaluateClip(pose, 0, time, token);
            Assert.Equal(frame, clip.FrameAt(pose));
            evaluator.EvaluateLayers(pose, [new SceneAnimationLayer(0, time)], 0, token);
            Assert.Equal(frame, clip.FrameAt(pose));
            var expected = PosedGroups(actor.Source, index, frame, lights)
                .Concat(PosedGroups(actor.BoardSource, index, frame, lights)).ToArray();
            Assert.Equal(expected.Length, pose.Instances.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                var mesh = pose.Instances[i].MeshIndex;
                var group = expected[mesh];
                var actual = pose.GetWorldPositions(i).Span;
                Assert.Equal(group.Vertices.Count, actual.Length);
                for (var v = 0; v < actual.Length; v++)
                {
                    var p = group.Vertices[v].Position;
                    Assert.InRange(Vector3.Distance(actual[v], new Vector3(p.X, p.Z, -p.Y)), 0f, 1e-5f);
                    var rgb = group.Vertices[v].Color;
                    var r = (int)MathF.Round(rgb.X * 31);
                    var g = (int)MathF.Round(rgb.Y * 31);
                    var b = (int)MathF.Round(rgb.Z * 31);
                    if ((group.Material.PolygonAttr >> 4 & 3) == 2 && !clip.UsesFragmentToon(mesh))
                        r = g = b = r switch { < 16 => 8, < 28 => 31, _ => 16 };
                    Assert.Equal((short)(r | g << 5 | b << 10), clip.Colors[mesh][frame * actual.Length + v]);
                }
            }
        }
    }

    private static IEnumerable<NdsGeometryGroup> PosedGroups(ArchiveAssetSource source, int index, int frame,
        NdsGxLight[] lights)
    {
        var data = source.ReadBytes();
        Assert.True(NdsGeometryFile.TryParseValidated(data, out var geometry));
        Assert.True(NdsModelCompanions.TryReadSetIds(source, out var set, out var piece));
        var bytes = source.TryReadCompanion(NdsModelSet.ClipName(set, piece, index)[2..]);
        Assert.NotNull(bytes);
        Assert.True(NdsAnimationFile.TryParse(bytes, out var clip));
        var posed = NdsPoseScatter.Apply(data, geometry, clip, frame);
        return NdsGxInterpreter.RunPlaced(posed, geometry, new NdsGxPlacedLighting(lights, NdsGxDirectionMatrix.Identity))
            .Where(group => group.Indices.Count > 0);
    }
}

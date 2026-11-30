using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsSkaterPortraitTests(TestPaths paths)
{
    [CorpusFact]
    public async Task PlayableRosterUsesPosedHeadAndSelectionDeckShading()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "American Sk8land USA cartridge unavailable");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var actors = NdsSkaterCatalog.ReadCartridge(Assert.IsType<ArchiveAssetBackend>(owner.BorrowArchive()), owner, token);
        Assert.Equal(12, actors.Count);
        var headSlots = new HashSet<int>();
        foreach (var actor in actors)
        {
            var model = NdsSkaterModel.BuildSelectionPose(actor, token);
            Assert.True(NdsStaticSceneAdapter.TryAdaptSkater(model, actor.Id, out var scene, out var reason, token), reason);
            var head = Assert.IsType<NdsSkaterPortrait>(Assert.IsType<NdsSkaterNativeSource>(model.NativeSource).Portrait);
            headSlots.Add(head.MeshIndex);
            if (actor.Id == "hawk")
            {
                Assert.InRange(head.Forward.X, -.31f, -.27f);
                Assert.InRange(head.Forward.Z, .94f, .98f);
            }
            var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene!, cancellationToken: token);
            var pose = evaluator.CreateWorkspace(0, token);
            evaluator.EvaluateRest(pose, token);
            var bounds = ScenePoseBounds.Measure(pose, token) ?? throw new InvalidDataException($"No geometry for {actor.DisplayName}.");
            Assert.True(head.TryFrame(pose, bounds, 1, out var frame, token));
            Assert.InRange(Vector3.Dot(-frame!.Pose.Forward, head.Forward), .9f, .98f);
            Assert.InRange(frame.Lens.VerticalExtent, .15f, .85f);

            var colors = scene!.Meshes.Where(mesh => mesh.Name.StartsWith("board_", StringComparison.Ordinal))
                .SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices)
                .Select(vertex => vertex.Color).Distinct().ToList();
            Assert.All(colors, color => Assert.True(color.X == color.Y && color.Y == color.Z));
            Assert.Equal([8f / 31, 1f], colors.Select(color => color.X).Distinct().Order());
        }
        Assert.True(headSlots.Count > 1, "The retail roster contains multiple material orders for its head draws.");
    }
}

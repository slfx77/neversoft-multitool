// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxSkaterBodyFocusTests(TestPaths paths)
{
    [Theory]
    [InlineData("secret2.psx", true)]
    [InlineData("bam.psx", false)]
    [InlineData("steam2.psx", false)]
    public void AutomaticFramingKeepsNearbyBoardsAndRetainsParkedDeckForInspection(string file, bool parked)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
        var exe = paths.FindSampleFile(build, ThpsPsxRoster.Thps3ExecutableName);
        Assert.SkipWhen(exe is null, "The original US THPS3 PlayStation disc is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(ThpsPsxInstall.ReadRoster(exe, token), candidate => candidate.GameplayFile == file);
        var source = new FileSystemAssetSource(ThpsPsxInstall.FindLoose(Path.GetDirectoryName(exe)!, row)!);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = file, SourceKind = ModelSourceKind.Psx, OutputStem = row.Name,
            PsxSkater = row, CancellationToken = token
        });
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(document, file, out var scene, out var reason, token), reason);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        presentation.Update(pose, null, token);
        var view = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, null, 10, pose));
        var automatic = PsxSkaterBodyFocus.ForView(pose, null, false, token);
        var explicitAngle = PsxSkaterBodyFocus.ForView(pose, view.Azimuth, false, token);
        Assert.Null(explicitAngle);
        Assert.Null(PsxSkaterBodyFocus.ForView(pose, null, true, token));
        Assert.NotNull(MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token, null, out var openingBounds));
        Assert.Equal(parked, openingBounds is not null);
        Assert.Equal(parked, automatic is not null);
        var full = MeshNativePngCapturePlan.Create(pose, presentation, 256, view.Azimuth, view.Elevation, token, bodyFocus: explicitAngle);
        var framed = MeshNativePngCapturePlan.Create(pose, presentation, 256, view.Azimuth, view.Elevation, token, bodyFocus: automatic);
        Assert.NotNull(full);
        Assert.NotNull(framed);
        if (!parked)
        {
            Assert.Equal((full.Width, full.Height), (framed.Width, framed.Height));
            Assert.Equal(full.Camera.ViewProjection, framed.Camera.ViewProjection);
            return;
        }

        Assert.NotNull(openingBounds);
        Assert.NotNull(automatic);
        Assert.Equal(openingBounds.Center, automatic.Body.Center);
        Assert.Equal((256, 151), (full.Width, full.Height));
        Assert.Equal(256, framed.Height);
        Assert.True(framed.Width < framed.Height);
        var board = Assert.Single(scene.Skins[0].JointNodeIndices,
            node => scene.Nodes[node].Name.EndsWith("_board", StringComparison.OrdinalIgnoreCase));
        var deck = pose.WorldMatrices.Span[board].Translation;
        var bodyView = Vector3.Transform(deck, framed.Camera.ViewProjection);
        var allView = Vector3.Transform(deck, full.Camera.ViewProjection);
        Assert.True(MathF.Abs(bodyView.X) > 1);
        Assert.InRange(bodyView.Z, 0f, 1f);
        Assert.InRange(allView.X, -1f, 1f);
        Assert.InRange(allView.Z, 0f, 1f);
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            var instance = pose.Instances[i];
            var primitive = scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            var positions = pose.GetWorldPositions(i).Span;
            foreach (var vertex in primitive.Indices)
            {
                var screen = Vector3.Transform(positions[vertex], framed.Camera.ViewProjection);
                Assert.InRange(screen.Z, 0f, 1f);
                if (automatic.IsBoardVertex(primitive, vertex)) continue;
                Assert.InRange(screen.X, -1.00001f, 1.00001f);
                Assert.InRange(screen.Y, -1.00001f, 1.00001f);
            }
        }
    }
}

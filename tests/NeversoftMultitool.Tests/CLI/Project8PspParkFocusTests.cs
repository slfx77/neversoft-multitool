// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Project8PspParkFocusTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("datap")]
    [InlineData("datap.wad")]
    public async Task ChicagoFramesTheCollisionCourseInsideItsEnclosingMainDraws(string input)
    {
        const string game = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail Project 8 PSP is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(game), "PSP_GAME", "USRDIR", input);
        Assert.SkipUnless(Directory.Exists(path) || File.Exists(path), "Retail Project 8 PSP input is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var selected = NamedParkRenderInput.Open(path, "Chicago", token);
        await using var owner = selected.Inputs;
        var park = selected.Psp;
        Assert.NotNull(park);
        var doc = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = selected.Scene,
            FileName = selected.Scene.EntryName,
            OutputStem = park.LevelStem,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var focus = PspProject8ParkFocus.Measure(park, doc, token);
        Assert.NotNull(focus);
        var bounds = focus.Bounds;
        var opening = focus.OpeningCamera(480f / 272, 10);
        Assert.NotNull(opening);
        Assert.InRange(Vector3.Distance(opening.Pose.Position, new Vector3(-7.334098f, 602.5259f, 1672.318f)), 0, .01f);
        Assert.True(opening.Pose.Forward.Z < -.98f && opening.Pose.Forward.Y < 0);
        Assert.Equal(new Vector3(-2034.9375f, -56.1875f, -1858.625f), bounds.Minimum);
        Assert.Equal(new Vector3(2337.25f, 1614.8125f, 1951.5625f), bounds.Maximum);
        Assert.True(PspRemixParkSceneAdapter.TryAdapt(doc, selected.Scene.DisplayName, park, out var scene,
            out var reason, token), reason);
        Assert.NotNull(scene);
        Assert.Contains(scene.Nodes, node => node.Presentation?.IsSky == true);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(pose, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        presentation.Update(pose, CameraFraming.Perspective(bounds, Vector3.One, Vector3.UnitY, MathF.PI / 3, 1, .01), token);
        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 480, 0, 0, token,
            parkFocus: bounds, clipBeforePark: true);
        Assert.NotNull(plan);
        Assert.InRange(Vector3.Transform(bounds.Minimum, plan.Camera.ViewProjection).Z, 0, 1);
        Assert.InRange(Vector3.Transform(bounds.Maximum, plan.Camera.ViewProjection).Z, 0, 1);
        // The main GE dome has two surviving vertices on opposite sides of this course.
        Assert.True(Vector3.Transform(new Vector3(13954.75f, 493, 0), plan.Camera.ViewProjection).Z < 0);
        Assert.InRange(Vector3.Transform(new Vector3(-13954.75f, 493, 0), plan.Camera.ViewProjection).Z, 0, 1);
    }
}

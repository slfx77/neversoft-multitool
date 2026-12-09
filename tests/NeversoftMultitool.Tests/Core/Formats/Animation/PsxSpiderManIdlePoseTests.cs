// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Checks the clip a still picture of a Spider-Man figure stands in, and that only the still route's parse carries
///     it.
/// </summary>
public sealed class PsxSpiderManIdlePoseTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string TonyHawk = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string TonyHawk2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>
    ///     The gameplay idle even where the viewer opens with another clip (scorpion's first list opens with 15, Doc
    ///     Ock's with 0), jjjj's one-frame standing clip rather than the run the viewer opens him with (10), otherwise
    ///     the first clip of the row's first list (brock's is 1, ock_suit's 0).
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="clip">The clip the picture shows.</param>
    [Theory]
    [InlineData("henchman", 0)]
    [InlineData("thug", 3)]
    [InlineData("police", 3)]
    [InlineData("swat", 3)]
    [InlineData("scorpion", 0)]
    [InlineData("jjjj", 0)]
    [InlineData("docock", 5)]
    [InlineData("superock", 1)]
    [InlineData("brock", 1)]
    [InlineData("ock_suit", 0)]
    public void PicksTheIdleClip(string stem, int clip)
    {
        var shell = ReadShellBeside(stem);

        Assert.Equal(clip, PsxSpiderManIdlePose.ChooseClip(shell, stem + ".psx"));
    }

    /// <summary>A file the character viewer does not show keeps the pose its parts are stored in.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    [Theory]
    [InlineData("hostagef")]
    [InlineData("mj")]
    public void AFileWithoutAViewerRowStaysAtRest(string stem)
    {
        var shell = ReadShellBeside(stem);

        Assert.Null(shell.FindViewerRow(stem));
        Assert.Null(PsxSpiderManIdlePose.ChooseClip(shell, stem + ".psx"));
        Assert.Empty(Parse(SpiderMan, stem, stillPose: true, out _).Animations);
    }

    /// <summary>The still route's parse carries exactly the chosen clip; a default parse carries none.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    [Theory]
    [InlineData("henchman")] // A v1 (0x2A) bank.
    [InlineData("blackcat")] // A v2 (0x2C) bank.
    public void OnlyTheStillParseCarriesTheClip(string stem)
    {
        var token = TestContext.Current.CancellationToken;
        var still = Parse(SpiderMan, stem, stillPose: true, out var path);
        var stored = Parse(SpiderMan, stem, stillPose: false, out _);

        Assert.Single(still.Animations);
        Assert.Empty(stored.Animations);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(still, path, Path.GetFileName(path), out var posed, out var reason, token), reason);
        Assert.Single(posed.Animations);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(stored, path, Path.GetFileName(path), out var rest, out reason, token), reason);
        Assert.Empty(rest.Animations);
    }

    /// <summary>
    ///     At the first frame of its idle a figure stands as in its stored pose: the head above the torso and the height
    ///     within 15%. These banks are v1, whose part translations are absolute, so the parse flattens the skeleton.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="head">The head part.</param>
    /// <param name="torso">The torso part.</param>
    [Theory]
    [InlineData("henchman", 13, 12)]
    [InlineData("thug", 8, 7)]
    [InlineData("police", 8, 7)]
    [InlineData("swat", 8, 7)]
    public void ThePosedFigureStandsLikeItsStoredPose(string stem, int head, int torso)
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse(SpiderMan, stem, stillPose: true, out var path);
        Assert.All(Assert.Single(document.Skeletons).Bones, bone => Assert.Equal(-1, bone.ParentIndex));
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        var joints = Assert.Single(scene.Skins).JointNodeIndices;
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);

        evaluator.EvaluateRest(pose, token);
        AssertHeadAboveTorso(pose, joints[head], joints[torso]);
        var restHeight = Height(ScenePoseBounds.Measure(pose, token));
        evaluator.EvaluateClip(pose, 0, 0f, token);
        AssertHeadAboveTorso(pose, joints[head], joints[torso]);
        var posedHeight = Height(ScenePoseBounds.Measure(pose, token));

        Assert.InRange(posedHeight, restHeight * 0.85f, restHeight * 1.15f);
    }

    /// <summary>A part the game hides stays out of the posed picture: the posed parse binds the same parts.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="hidden">The parts the game hides on this figure.</param>
    [Theory]
    [InlineData("symbi_02", new[] { 15 })]
    [InlineData("spidey", new[] { 6, 11 })]
    public void APosedFigureKeepsItsHiddenPartsHidden(string stem, int[] hidden)
    {
        var still = Parse(SpiderMan, stem, stillPose: true, out _);
        var drawn = DrawnParts(still);

        Assert.Single(still.Animations);
        Assert.All(hidden, part => Assert.DoesNotContain(part, drawn));
        Assert.Equal(DrawnParts(Parse(SpiderMan, stem, stillPose: false, out _)), drawn);
    }

    /// <summary>A skater keeps its own pose or none: the still route's request changes nothing for it.</summary>
    /// <param name="build">The build folder.</param>
    /// <param name="stem">The model file's name without extension.</param>
    [Theory]
    [InlineData(TonyHawk, "hawk")]
    [InlineData(TonyHawk2, "hawk2")]
    public void ATonyHawkSkaterIsUnaffected(string build, string stem)
    {
        var still = Parse(build, stem, stillPose: true, out _);
        var stored = Parse(build, stem, stillPose: false, out _);

        Assert.Equal(stored.Animations.Select(clip => clip.Name), still.Animations.Select(clip => clip.Name));
        Assert.Equal(stored.Skeletons.SelectMany(skeleton => skeleton.Bones).Select(bone => bone.ParentIndex),
            still.Skeletons.SelectMany(skeleton => skeleton.Bones).Select(bone => bone.ParentIndex));
    }

    private static void AssertHeadAboveTorso(ScenePoseWorkspace pose, int head, int torso)
    {
        var world = pose.WorldMatrices.Span;
        Assert.True(world[head].Translation.Y > world[torso].Translation.Y,
            $"The head joint is at {world[head].Translation}, the torso joint at {world[torso].Translation}.");
    }

    private static float Height(Bounds3? bounds)
    {
        Assert.NotNull(bounds);
        return bounds.Maximum.Y - bounds.Minimum.Y;
    }

    private static int[] DrawnParts(NmtModelDocument document) =>
        Assert.Single(document.Meshes).Primitives
            .SelectMany(part => part.Skin!.Influences.Select(vertex => vertex.Joint0)).Distinct().Order().ToArray();

    private PsxSpiderManShell ReadShellBeside(string stem)
    {
        var path = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(path is null, $"The original {SpiderMan} disc files are unavailable.");
        var shell = PsxSpiderManShell.TryRead(new FileSystemAssetSource(path), TestContext.Current.CancellationToken);
        Assert.NotNull(shell);
        return shell;
    }

    private NmtModelDocument Parse(string build, string stem, bool stillPose, out string path)
    {
        var found = paths.FindSampleFile(build, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {build} disc files are unavailable.");
        path = found!;
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.Psx,
            PsxStillPose = stillPose,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }
}

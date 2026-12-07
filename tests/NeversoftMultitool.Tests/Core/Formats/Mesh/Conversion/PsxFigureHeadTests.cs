// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks the head parts a still PlayStation figure's tile is cropped to, and the face-and-upper-shoulders crop the
///     shared head rule measures from them.
/// </summary>
public sealed class PsxFigureHeadTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The minimum radius the tile style frames a character with (NativeSceneThumbnailStyle.Frame).</summary>
    private const double MinimumRadius = 0.01;

    /// <summary>The head parts are the parts with a head's name, as mesh indices in file order.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="parts">The head parts.</param>
    [Theory]
    [InlineData("henchman", new[] { 13 })] // Spidey_OcThug_Head01.
    [InlineData("brock", new[] { 8 })] // Brock_Head01.
    [InlineData("rhino", new[] { 15 })] // Spidey_Rhino_Head; its other head, part 16, has no name in the table.
    [InlineData("swat", new[] { 8 })] // Spidey_Swat_Head01.
    [InlineData("blackcat", new[] { 16 })]
    [InlineData("mysterio", new int[0])] // Its head is no part of its own.
    [InlineData("mystview", new int[0])]
    [InlineData("control", new int[0])]
    [InlineData("turret", new int[0])]
    public void FindsTheHeadParts(string stem, int[] parts)
    {
        var file = Native(Parse(stem, stillPose: false, out _)).File;
        var found = PsxCharacterSubject.HeadParts(file);

        Assert.Equal(parts, found);
        Assert.Equal(found.Length != 0, PsxCharacterSubject.HasAHeadPart(file));
    }

    /// <summary>A tile is cropped to a head part the import draws; a figure with none keeps the whole figure.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="parts">The drawn head parts.</param>
    [Theory]
    [InlineData("henchman", new[] { 13 })]
    [InlineData("rhino", new[] { 15 })]
    [InlineData("mysterio", new int[0])]
    public void TheDrawnHeadPartsAreTheCandidates(string stem, int[] parts)
    {
        var native = Native(Parse(stem, stillPose: false, out _));

        Assert.Equal(parts, PsxFigureHead.Find(native).Parts.ToArray());
    }

    /// <summary>A head part the import leaves out is no candidate, and nothing is measured without one.</summary>
    [Fact]
    public void AHeadPartTheImportLeavesOutIsNoCandidate()
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse("henchman", stillPose: false, out var path);
        var native = Native(document) with { UndrawnObjectIndices = new HashSet<int> { 13 } };
        var figure = PsxFigureHead.Find(native);
        var pose = RestPose(document, path);

        Assert.Equal(new[] { 13 }, PsxCharacterSubject.HeadParts(native.File));
        Assert.Empty(figure.Parts);
        Assert.False(figure.TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out var facing, token));
        Assert.Null(region);
        Assert.Equal(Vector3.Zero, facing);
    }

    /// <summary>A workspace that holds no pose yet measures nothing, and the tile keeps the whole figure.</summary>
    [Fact]
    public void NothingIsMeasuredBeforeAPoseIsPublished()
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse("henchman", stillPose: false, out var path);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        var pose = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token).CreateWorkspace(scene.DefaultSceneIndex, token);

        Assert.False(PsxFigureHead.Find(Native(document)).TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out _, token));
        Assert.Null(region);
    }

    /// <summary>
    ///     The crop is tighter than the whole-figure frame and holds the posed head: across the middle of the tile, its
    ///     crown the shared margin below the top edge and no taller than the shared share of the height. The facing is
    ///     the figure's front turned as the pose turns the head, and the camera looks at it from the shared side.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="head">The head part.</param>
    /// <param name="posed">Whether the figure stands at the start of its idle clip rather than in its stored pose.</param>
    [Theory]
    [InlineData("henchman", 13, false)]
    [InlineData("henchman", 13, true)] // A v1 (0x2A) clip: absolute part matrices on a flat skeleton.
    [InlineData("blackcat", 16, false)]
    [InlineData("blackcat", 16, true)] // A v2 (0x2C) clip on the file's hierarchy.
    public void TheCropHoldsThePosedHeadHighInTheTile(string stem, int head, bool posed)
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse(stem, posed, out var path);
        var figure = PsxFigureHead.Find(Native(document));
        Assert.Equal(new[] { head }, figure.Parts.ToArray());
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        var joints = Assert.Single(scene.Skins).JointNodeIndices;
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        if (posed)
        {
            Assert.Single(scene.Animations);
            evaluator.EvaluateClip(pose, 0, 0f, token);
        }
        else
        {
            evaluator.EvaluateRest(pose, token);
        }

        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(figure.TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out var facing, token));

        // The tile style frames a character with the shared portrait camera: the whole figure without a region.
        var whole = PortraitFraming.Create(bounds, Vector3.UnitZ, Vector3.UnitY, 1f, MinimumRadius);
        var crop = PortraitFraming.Create(bounds, facing, Vector3.UnitY, 1f, MinimumRadius, region);
        Assert.True(crop.Lens.VerticalExtent < whole.Lens.VerticalExtent / 2,
            $"The crop is {crop.Lens.VerticalExtent} high, the whole-figure frame {whole.Lens.VerticalExtent}.");

        // Clip space: X runs right and Y up, each from -1 to 1 across the tile.
        var (low, high) = ProjectPart(pose, joints[head], crop);
        Assert.True(low.X >= -1 && high.X <= 1 && low.Y >= -1 && high.Y <= 1, $"The head spans {low} to {high}.");
        Assert.InRange((1.0 - high.Y) / 2, PortraitHeadNode.CrownMargin - 0.005, PortraitHeadNode.CrownMargin + 0.005);
        Assert.InRange((low.X + high.X) / 2.0, -0.01, 0.01);
        Assert.InRange((high.Y - low.Y) / 2.0, 0.0, PortraitHeadNode.HeadShare + 0.005);

        var turned = Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[head]);
        turned.Y = 0;
        Assert.True(Vector3.Dot(Vector3.Normalize(turned), facing) > 0.999f, $"The head faces {turned}, the crop {facing}.");
        // The character camera stands 30 degrees to the side of the facing and 10 degrees above it.
        Assert.InRange(Vector3.Dot(-crop.Pose.Forward, facing), 0.84f, 0.865f);
        if (!posed)
        {
            Assert.True(Vector3.Dot(facing, Vector3.UnitZ) > 0.9999f, $"The stored pose faces {facing}.");
        }
    }

    /// <summary>Projects every drawn corner bound to one part's joint and returns the extent in clip space.</summary>
    private static (Vector2 Low, Vector2 High) ProjectPart(ScenePoseWorkspace pose, int jointNode, CameraFrame frame)
    {
        var low = new Vector2(float.PositiveInfinity);
        var high = new Vector2(float.NegativeInfinity);
        for (var index = 0; index < pose.Instances.Count; index++)
        {
            var instance = pose.Instances[index];
            if (instance.SkinIndex is not { } skinIndex)
            {
                continue;
            }

            var joints = pose.Document.Skins[skinIndex].JointNodeIndices;
            var primitive = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            var influences = primitive.SkinInfluences;
            Assert.NotNull(influences);
            var positions = pose.GetWorldPositions(index).Span;
            foreach (var vertex in primitive.Indices)
            {
                if (!IsBoundTo(influences, vertex, joints, jointNode))
                {
                    continue;
                }

                var clip = Vector4.Transform(new Vector4(positions[vertex], 1), frame.ViewProjection);
                low = Vector2.Min(low, new Vector2(clip.X, clip.Y));
                high = Vector2.Max(high, new Vector2(clip.X, clip.Y));
            }
        }

        Assert.True(low.X <= high.X, "No drawn corner is bound to the part's joint.");
        return (low, high);
    }

    private static bool IsBoundTo(SceneSkinInfluences influences, int vertex, IReadOnlyList<int> joints, int jointNode)
    {
        var offset = vertex * influences.InfluencesPerVertex;
        for (var slot = 0; slot < influences.InfluencesPerVertex; slot++)
        {
            if (influences.Weights[offset + slot] > 0 && joints[influences.JointIndices[offset + slot]] == jointNode)
            {
                return true;
            }
        }

        return false;
    }

    private static PsxNativeSource Native(NmtModelDocument document) =>
        Assert.IsType<PsxNativeSource>(document.NativeSource);

    private static ScenePoseWorkspace RestPose(NmtModelDocument document, string path)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        return pose;
    }

    private NmtModelDocument Parse(string stem, bool stillPose, out string path)
    {
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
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

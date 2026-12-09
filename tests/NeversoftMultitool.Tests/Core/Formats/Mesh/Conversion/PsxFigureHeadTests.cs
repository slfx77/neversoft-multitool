// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks the head parts a still PlayStation figure's tile is cropped to, the head found for a figure that names
///     none, and the face-and-upper-shoulders crop the shared head rule measures from them.
/// </summary>
public sealed class PsxFigureHeadTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string TonyHawk2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>The minimum radius the tile style frames a character with (NativeSceneThumbnailStyle.Frame).</summary>
    private const double MinimumRadius = 0.01;

    /// <summary>The bottom of a head with nothing attached: the crown margin plus the head's share.</summary>
    private const double HeadAloneBottom = PortraitHeadNode.CrownMargin + PortraitHeadNode.HeadShare;

    /// <summary>The bottom of a whole head that sets the crop: the crown margin above the bottom edge.</summary>
    private const double EasedBottom = 1 - PortraitHeadNode.CrownMargin;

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
        var file = Native(Parse(SpiderMan, stem, stillPose: false, out _)).File;
        var found = PsxCharacterSubject.HeadParts(file);

        Assert.Equal(parts, found);
        Assert.Equal(found.Length != 0, PsxCharacterSubject.HasAHeadPart(file));
    }

    /// <summary>
    ///     A tile is cropped to a head part the import draws; a figure that names its hips but no head has its head
    ///     found by the shared rule; any other keeps the whole figure.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="parts">The drawn head parts.</param>
    /// <param name="findsHead">Whether the shared rule finds the head.</param>
    [Theory]
    [InlineData("henchman", new[] { 13 }, false)]
    [InlineData("rhino", new[] { 15 }, false)]
    [InlineData("mysterio", new int[0], true)] // Spidey_Mysterio_Hips01.
    [InlineData("mystview", new int[0], true)]
    [InlineData("control", new int[0], false)]
    [InlineData("turret", new int[0], false)]
    public void TheDrawnHeadPartsAreTheCandidates(string stem, int[] parts, bool findsHead)
    {
        var native = Native(Parse(SpiderMan, stem, stillPose: false, out _));
        var figure = PsxFigureHead.Find(native);

        Assert.Equal(parts, figure.Parts.ToArray());
        Assert.Equal(findsHead, figure.FindsHead);
    }

    /// <summary>A head part the import leaves out is no candidate, no head is found, and nothing is measured.</summary>
    [Fact]
    public void AHeadPartTheImportLeavesOutIsNoCandidate()
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse(SpiderMan, "henchman", stillPose: false, out var path);
        var native = Native(document) with { UndrawnObjectIndices = new HashSet<int> { 13 } };
        var figure = PsxFigureHead.Find(native);
        var (pose, _) = Pose(document, path, posed: false);

        Assert.Equal(new[] { 13 }, PsxCharacterSubject.HeadParts(native.File));
        Assert.Empty(figure.Parts);
        Assert.False(figure.FindsHead);
        Assert.False(figure.TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out var facing, token));
        Assert.Null(region);
        Assert.Equal(Vector3.Zero, facing);
    }

    /// <summary>
    ///     A THPS2 skater opened outside its install names its head (hawk_head beside hawk_pelvis) though not its hips
    ///     (hawk_pelvis is no _Hips01 or _Pelvis01), so its tile is cropped to the head like a Spider-Man figure's.
    /// </summary>
    [Fact]
    public void ASkaterNamingItsHeadButNoHipsIsCroppedToTheHead()
    {
        var native = Native(Parse(TonyHawk2, "hawk2", stillPose: false, out _));
        var figure = PsxFigureHead.Find(native);

        Assert.True(PsxCharacterSubject.HasAHeadPart(native.File));
        Assert.False(PsxCharacterSubject.HasAHipsPart(native.File));
        Assert.NotEmpty(figure.Parts);
        Assert.False(figure.FindsHead);
    }

    /// <summary>A workspace that holds no pose yet measures nothing, and the tile keeps the whole figure.</summary>
    [Fact]
    public void NothingIsMeasuredBeforeAPoseIsPublished()
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse(SpiderMan, "henchman", stillPose: false, out var path);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        var pose = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token).CreateWorkspace(scene.DefaultSceneIndex, token);

        Assert.False(PsxFigureHead.Find(Native(document)).TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out _, token));
        Assert.Null(region);
    }

    /// <summary>
    ///     The crop is tighter than the whole-figure frame and holds the whole head: the head part, the parts below it in
    ///     the file's hierarchy and the parts at its own place. The whole head's top is the shared margin below the top
    ///     edge and the head is across the middle of the tile. A head with nothing outside its own crop takes the shared
    ///     share of the height, as before; Venom's jaw and tongue, symbi_02's mouth and the Torch's flame ease the crop
    ///     out until the whole head ends the same margin above the bottom edge. The facing is the figure's front turned
    ///     as the pose turns the head, and the camera looks at it from the shared side.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="whole">The whole head's parts as file objects, the head part first: a corpus fact.</param>
    /// <param name="posed">Whether the figure stands at the start of its idle clip rather than in its stored pose.</param>
    /// <param name="share">The head part's share of the tile height.</param>
    /// <param name="shareTolerance">The tolerance on the share.</param>
    /// <param name="bottom">The whole head's lowest point, as a share of the tile height below its top edge.</param>
    /// <param name="bottomTolerance">The tolerance on the lowest point.</param>
    [Theory]
    [InlineData("henchman", new[] { 13 }, false, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)]
    [InlineData("henchman", new[] { 13 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)] // v1 (0x2A).
    [InlineData("blackcat", new[] { 16 }, false, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)]
    [InlineData("blackcat", new[] { 16 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)] // v2 (0x2C).
    [InlineData("rhino", new[] { 15 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)]
    [InlineData("spidey", new[] { 7 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)]
    [InlineData("scorpion", new[] { 3 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)]
    [InlineData("swat", new[] { 8 }, true, PortraitHeadNode.HeadShare, .005, HeadAloneBottom, .005)] // Idle clip 3.
    [InlineData("lizman", new[] { 10, 9 }, false, PortraitHeadNode.HeadShare, .005, .877, .01)] // The jaw fits.
    [InlineData("venom", new[] { 16, 15, 17, 18, 19, 20 }, true, .499, .01, EasedBottom, .005)] // Jaw and tongue.
    [InlineData("symbi_02", new[] { 8, 7 }, true, .492, .01, EasedBottom, .005)] // The mouth, below on a flat clip.
    [InlineData("torch", new[] { 19, 20 }, true, .652, .01, EasedBottom, .005)] // The flame, a sibling at the head.
    public void TheCropHoldsTheWholeHeadInTheTile(string stem, int[] whole, bool posed, double share,
        double shareTolerance, double bottom, double bottomTolerance)
    {
        var token = TestContext.Current.CancellationToken;
        var document = Parse(SpiderMan, stem, posed, out var path);
        var figure = PsxFigureHead.Find(Native(document));
        var head = whole[0];
        Assert.Equal(new[] { head }, figure.Parts.ToArray());
        Assert.False(figure.FindsHead);
        var (pose, joints) = Pose(document, path, posed);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(figure.TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out var facing, token));

        // The tile style frames a character with the shared portrait camera: the whole figure without a region.
        var wholeFigure = PortraitFraming.Create(bounds, Vector3.UnitZ, Vector3.UnitY, 1f, MinimumRadius);
        var crop = PortraitFraming.Create(bounds, facing, Vector3.UnitY, 1f, MinimumRadius, region);
        Assert.True(crop.Lens.VerticalExtent < wholeFigure.Lens.VerticalExtent / 2,
            $"The crop is {crop.Lens.VerticalExtent} high, the whole-figure frame {wholeFigure.Lens.VerticalExtent}.");

        // Clip space: X runs right and Y up, each from -1 to 1 across the tile.
        var (headLow, headHigh) = ProjectParts(pose, new HashSet<int> { joints[head] }, crop);
        var (low, high) = ProjectParts(pose, whole.Select(part => joints[part]).ToHashSet(), crop);
        Assert.True(low.X >= -1 && high.X <= 1 && low.Y >= -1 && high.Y <= 1, $"The whole head spans {low} to {high}.");
        Assert.InRange((1.0 - high.Y) / 2, PortraitHeadNode.CrownMargin - 0.005, PortraitHeadNode.CrownMargin + 0.005);
        Assert.InRange((1.0 - low.Y) / 2, bottom - bottomTolerance, bottom + bottomTolerance);
        Assert.InRange((headHigh.Y - headLow.Y) / 2.0, share - shareTolerance, share + shareTolerance);
        Assert.InRange((headLow.X + headHigh.X) / 2.0, -0.01, 0.01);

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

    /// <summary>
    ///     Mysterio names no head, so the shared rule finds one: his chest (object 1), the highest part across his middle,
    ///     cut where his biceps (objects 3 and 7), the parts hanging beside it, top out as built. That leaves the bowl and
    ///     the collar above the arms, which take the shared share of the height below the shared margin, cropped by
    ///     height alone to about a quarter of his height, so the collar is cut at the sides.
    /// </summary>
    [Fact]
    public void MysterioIsFramedOnTheTopOfHisChest()
    {
        var document = Parse(SpiderMan, "mysterio", stillPose: false, out var path);
        var (pose, joints) = Pose(document, path, posed: false);

        var (crop, _, high) = AssertFramedOnTheChest(PsxFigureHead.Find(Native(document)), pose, joints);

        Assert.InRange(crop.Lens.VerticalExtent, 333.9 - 3, 333.9 + 3);
        Assert.True(high.X > 1, $"The collar above the arms reaches {high.X} of the half-width and is cut.");
    }

    /// <summary>The viewer's Mysterio is framed the same way at the start of its viewer clip, cut where it was built.</summary>
    [Fact]
    public void MystviewIsFramedInItsViewerPose()
    {
        var document = Parse(SpiderMan, "mystview", stillPose: true, out var path);
        var (pose, joints) = Pose(document, path, posed: true);

        AssertFramedOnTheChest(PsxFigureHead.Find(Native(document)), pose, joints);
    }

    /// <summary>Checks a found Mysterio crop: the chest above the biceps' top as built, high in the tile.</summary>
    /// <param name="figure">The figure's head, which names no part and finds one.</param>
    /// <param name="pose">The published still pose.</param>
    /// <param name="joints">The skin's joints, joint i being object i.</param>
    /// <returns>The tile's frame and the found chest's extent in clip space.</returns>
    private static (CameraFrame Crop, Vector2 Low, Vector2 High) AssertFramedOnTheChest(PsxFigureHead figure,
        ScenePoseWorkspace pose, IReadOnlyList<int> joints)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Empty(figure.Parts);
        Assert.True(figure.FindsHead);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(figure.TryMeasure(pose, Vector3.UnitZ, 1f, out var region, out var facing, token));

        var wholeFigure = PortraitFraming.Create(bounds, Vector3.UnitZ, Vector3.UnitY, 1f, MinimumRadius);
        var crop = PortraitFraming.Create(bounds, facing, Vector3.UnitY, 1f, MinimumRadius, region);
        Assert.True(crop.Lens.VerticalExtent < wholeFigure.Lens.VerticalExtent / 3,
            $"The crop is {crop.Lens.VerticalExtent} high, the whole-figure frame {wholeFigure.Lens.VerticalExtent}.");
        var limbs = BindTop(pose, new HashSet<int> { joints[3], joints[7] });
        Assert.InRange(limbs, 384.0, 384.1);
        var (low, high) = ProjectParts(pose, new HashSet<int> { joints[1] }, crop, limbs);
        Assert.InRange((1.0 - high.Y) / 2, PortraitHeadNode.CrownMargin - 0.005, PortraitHeadNode.CrownMargin + 0.005);
        Assert.InRange((high.Y - low.Y) / 2.0, PortraitHeadNode.HeadShare - 0.005, PortraitHeadNode.HeadShare + 0.005);
        Assert.InRange((low.X + high.X) / 2.0, -0.01, 0.01);
        return (crop, low, high);
    }

    /// <summary>
    ///     Projects every drawn corner bound to some of the given joints, built above a height, and returns the extent
    ///     in clip space.
    /// </summary>
    private static (Vector2 Low, Vector2 High) ProjectParts(ScenePoseWorkspace pose, IReadOnlySet<int> jointNodes,
        CameraFrame frame, double bindFloor = double.NegativeInfinity)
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
                if (!IsBoundTo(influences, vertex, joints, jointNodes) || primitive.Vertices[vertex].Position.Y <= bindFloor)
                {
                    continue;
                }

                var clip = Vector4.Transform(new Vector4(positions[vertex], 1), frame.ViewProjection);
                low = Vector2.Min(low, new Vector2(clip.X, clip.Y));
                high = Vector2.Max(high, new Vector2(clip.X, clip.Y));
            }
        }

        Assert.True(low.X <= high.X, "No drawn corner is bound to the parts' joints.");
        return (low, high);
    }

    /// <summary>The highest drawn corner bound to some of the given joints, where the figure was built.</summary>
    private static double BindTop(ScenePoseWorkspace pose, IReadOnlySet<int> jointNodes)
    {
        var top = double.NegativeInfinity;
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
            foreach (var vertex in primitive.Indices)
            {
                if (IsBoundTo(influences, vertex, joints, jointNodes))
                {
                    top = Math.Max(top, primitive.Vertices[vertex].Position.Y);
                }
            }
        }

        return top;
    }

    private static bool IsBoundTo(SceneSkinInfluences influences, int vertex, IReadOnlyList<int> joints,
        IReadOnlySet<int> jointNodes)
    {
        var offset = vertex * influences.InfluencesPerVertex;
        for (var slot = 0; slot < influences.InfluencesPerVertex; slot++)
        {
            if (influences.Weights[offset + slot] > 0 && jointNodes.Contains(joints[influences.JointIndices[offset + slot]]))
            {
                return true;
            }
        }

        return false;
    }

    private static PsxNativeSource Native(NmtModelDocument document) =>
        Assert.IsType<PsxNativeSource>(document.NativeSource);

    /// <summary>Publishes the still scene's stored pose, or the start of the one clip the still parse gave it.</summary>
    private static (ScenePoseWorkspace Pose, IReadOnlyList<int> Joints) Pose(NmtModelDocument document, string path,
        bool posed)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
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

        return (pose, Assert.Single(scene.Skins).JointNodeIndices);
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

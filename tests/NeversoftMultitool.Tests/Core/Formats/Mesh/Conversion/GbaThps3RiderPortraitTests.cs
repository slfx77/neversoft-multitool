using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaThps3RiderPortraitTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(0, null, 0)]  // Tony's standing pose
    [InlineData(14, 5, 61)]   // Wolverine's headgear and a turning pose
    public void CropFollowsOriginalFaceAndVisibleHeadgear(int skater, int? clipIndex, int frameIndex)
    {
        var path = paths.FindRetailThpsGbaRom(3);
        Assert.SkipWhen(path is null, "THPS3 GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var model = GbaThps3RiderModel.TryLocate(rom);
        Assert.NotNull(model);
        var pro = GbaThps3ProRoster.Read(rom).Single(entry => entry.Index == skater);
        var source = new GbaThps3RiderNativeSource(rom.AsSpan(pro.RecordOffset, GbaThps3ProRoster.RecordSize).ToArray(), rom)
        {
            Pro = pro
        };
        var document = ModelDocument.CreateNative(pro.Name, ModelSourceKind.GbaModel, source);
        var token = TestContext.Current.CancellationToken;
        Slfx77.Multitool.Core.Models.ModelDocument? scene;
        if (clipIndex is { } clip)
        {
            var sourceClip = GbaThps3RiderModel.ReadClips(rom, model)[clip];
            Assert.Equal(frameIndex, GbaThps3RiderModel.FrameForTick(rom, model, sourceClip.TickStart));
            Assert.True(GbaThps3RiderAnimatedWriter.TryPopulate(document, source, clip));
            Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, pro.Name, clip, out scene, out var reason, token), reason);
        }
        else
        {
            GbaThps3RiderGeometryWriter.Populate(document, source);
            Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, pro.Name, out scene, out var reason, token), reason);
        }
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        if (clipIndex.HasValue) evaluator.EvaluateClip(pose, 0, 0, token);
        else evaluator.EvaluateRest(pose, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        var portrait = GbaSkaterPortrait.FromSource(source);
        Assert.NotNull(portrait);
        Assert.True(portrait.TryFrame(pose, bounds, 1, out var frame, token));

        // Source indices and positions are independent of the regrouped output primitives.
        var original = GbaThps3RiderModel.ReadFrameVertices(rom, model, frameIndex);
        Vector3 Point(int index) => new(original[index][0] * 2, original[index][2] * 2, -original[index][1] * 2);
        var facing = Point(22) - Point(20);
        var azimuth = portrait.FacingAzimuth(pose);
        Assert.NotNull(azimuth);
        var angle = azimuth.Value * MathF.PI / 180;
        Assert.True(Vector3.Dot(Vector3.Normalize(new Vector3(facing.X, 0, facing.Z)),
            new Vector3(MathF.Cos(angle), 0, -MathF.Sin(angle))) > .999f);
        Vector2 Project(int index)
        {
            var projected = Vector4.Transform(new Vector4(Point(index), 1), frame.ViewProjection);
            return new Vector2(1 + projected.X / projected.W, 1 - projected.Y / projected.W) * .5f;
        }
        var nose = Project(22);
        Assert.InRange(nose.X, Project(19).X, Project(29).X);
        Assert.InRange(nose.Y, .24f, .47f);
        Assert.InRange(Project(0).Y, .76f, .96f);
        Assert.InRange(Project(68).Y, .52f, .98f);
        // The ordinary crown is topmost for Tony; Wolverine's projecting accessories
        // extend above his skull and must be present in his selected crop.
        var crown = Project(32).Y;
        if (skater == 0)
        {
            Assert.InRange(crown, .06f, .09f);
        }
        else
        {
            Assert.InRange(crown, .12f, .25f);
            Assert.InRange(MathF.Min(Project(108).Y, Project(109).Y), .06f, .08f);
        }
    }
}

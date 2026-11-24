using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaThps4ProModelTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(0, 212, 0x8C65, 0x6CE6)]
    [InlineData(1, 212, 0x9D0A, 0xDB8C)]
    [InlineData(14, 217, 0x0CB5, 0x83FF)]
    public void SelectedOutfitDrivesGeometryDeckAndPortrait(int index, int triangleCount, int body, int deck)
    {
        var (document, native) = Create(index);
        GbaThps4RiderGeometryWriter.Populate(document, native);
        var name = native.Pro!.Name;
        Assert.Equal(name, Assert.Single(document.Meshes).Name);
        Assert.Equal(triangleCount, document.TriangleCount);
        var page = Assert.Single(document.Textures);
        Assert.True(page.NearestFilter);
        using var pixels = Image.Load<Rgba32>(page.PngBytes!);
        Assert.Equal(Color555(body), pixels[0, 0]);
        Assert.Equal(Color555(deck), pixels[43, 0]);
        Assert.All(document.Materials, m => Assert.Equal(ModelAlphaMode.Mask, m.AlphaMode));

        var token = TestContext.Current.CancellationToken;
        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, name, out var scene, out var reason, token), reason);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(pose, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.NotNull(native.Portrait);
        Assert.True(native.Portrait.TryFrame(pose, bounds, 1, out var frame, token));
        var camera = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token, native.Portrait);
        Assert.NotNull(camera);
        // Original frame-zero back and nose are (0,158,-10) and (0,150,12) in document space.
        Assert.True(Vector3.Dot(-camera.Forward, Vector3.UnitZ) > .95f);
        var nose = Vector4.Transform(new Vector4(0, 150, 12, 1), frame.ViewProjection);
        Assert.InRange((1 + nose.X / nose.W) * .5f, .5f, .9f);
        Assert.InRange((1 - nose.Y / nose.W) * .5f, .2f, .85f);
    }

    [CorpusFact]
    public void MindysAlternateDeckUsesItsOriginalFacesAndClipTranslation()
    {
        var (document, native) = Create(14);
        Assert.True(GbaThps4RiderAnimatedWriter.TryPopulate(document, native, 3));
        var track = Assert.Single(document.Animations).MorphChannel!;
        Assert.All(track.Weights.Take(track.TargetCount), w => Assert.Equal(0f, w));
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives, p => p.Name == "m10");
        // Slot 2 is rebuilt from the face tail and header +0x48. Alternate corners 0,2,3
        // at clip 3's first tick (frame 62) form this triangle in the exported document.
        Assert.Contains(Enumerable.Range(0, primitive.TriangleCount), i =>
            primitive.Vertices[i * 3].Position == new Vector3(-12, -28, -40) &&
            primitive.Vertices[i * 3 + 1].Position == new Vector3(-12, -8, -40) &&
            primitive.Vertices[i * 3 + 2].Position == new Vector3(-12, -8, -50));
    }

    [CorpusFact]
    public void MissingSelectedDeckDoesNotProduceAPartiallyDressedRider()
    {
        var (document, native) = Create(1);
        var deckEntry = GbaThps4RiderTexturePage.DeckPartTable - 0x08000000 +
                        native.Pro!.DeckIndex * GbaThps4RiderTexturePage.PartEntryBytes;
        BinaryPrimitives.WriteUInt32LittleEndian(native.Rom.AsSpan(deckEntry + 4), 0);
        Assert.Throws<InvalidDataException>(() => GbaThps4RiderGeometryWriter.Populate(document, native));
        Assert.Empty(document.Meshes);
    }

    private (ModelDocument, GbaThps4RiderNativeSource) Create(int index)
    {
        var path = paths.FindSampleFiles("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "*.gba").SingleOrDefault();
        Assert.SkipWhen(path == null, "THPS4 GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var pro = GbaThps4ProRoster.Read(rom)[index];
        var record = rom.AsSpan(pro.RecordOffset, GbaThps4ProRoster.RecordSize).ToArray();
        var native = new GbaThps4RiderNativeSource(record, rom) { Pro = pro };
        return (ModelDocument.CreateNative(pro.Name, ModelSourceKind.GbaModel, native), native);
    }

    private static Rgba32 Color555(int value)
    {
        static byte Expand(int channel) => (byte)((channel << 3) | (channel >> 2));
        return new Rgba32(Expand(value & 31), Expand((value >> 5) & 31), Expand((value >> 10) & 31));
    }
}

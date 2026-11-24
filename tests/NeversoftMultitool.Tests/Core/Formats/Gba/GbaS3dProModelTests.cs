// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaS3dProModelTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", 0x8C65, 0x1D2C)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 0x256E, 0x0C86)]
    [InlineData("Tony Hawk's American Sk8land (2005-10, GBA - Final)", 0x256E, 0x14A5)]
    public void StaticAndAnimatedModelsWearTheSelectedProsBodyAndDeck(string build, int firstBody, int secondBody)
    {
        var path = paths.FindSampleFiles(build, "*.gba").SingleOrDefault();
        Assert.SkipWhen(path is null, $"{build} cartridge unavailable.");
        var archive = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
        using var lifetime = archive.FileSystem;
        var first = Load(0, null);
        var second = Load(1, null);
        var animated = Load(1, 3);
        Assert.Single(animated.Animations);
        Assert.Equal(Assert.Single(second.Textures).PngBytes, Assert.Single(animated.Textures).PngBytes);
        Assert.NotEqual(first.Textures[0].Name, second.Textures[0].Name);
        CheckPixels(first, firstBody, 0x5670);
        CheckPixels(second, secondBody, 0x0E3F);

        ModelDocument Load(int index, int? clip)
        {
            var entry = Assert.Single(archive.Entries, candidate => candidate.Size == GbaS3DProRoster.RecordSize &&
                candidate.Name.StartsWith($"{index:D2}_", StringComparison.Ordinal) &&
                candidate.Name.EndsWith(".chr.gba", StringComparison.Ordinal));
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                SourceKind = ModelSourceKind.GbaModel, Source = new ArchiveAssetSource(archive, entry),
                FileName = entry.Name, OutputStem = entry.Name,
                GbaAnimationIndices = clip.HasValue ? [clip.Value] : null
            });
            var native = Assert.IsType<GbaS3DNativeSource>(document.NativeSource);
            Assert.Equal(index, native.ProIndex);
            Assert.Equal(native.Pro!.Name, Assert.Single(document.Meshes).Name);
            Assert.All(document.Materials, material =>
            {
                Assert.Equal(0, material.TextureIndex);
                Assert.Equal(ModelAlphaMode.Mask, material.AlphaMode);
            });
            return document;
        }
    }

    [CorpusFact]
    public void MissingSelectedDeckOrOutfitPaletteDoesNotBorrowTheFirstPros()
    {
        var path = paths.FindSampleFiles("Tony Hawk's Underground (2003-10-27, GBA - Final)", "*.gba").SingleOrDefault();
        Assert.SkipWhen(path is null, "The THUG cartridge is unavailable.");
        var rom = File.ReadAllBytes(path);
        var profile = GbaS3DRiderTexturePage.Thug;
        const int romBase = 0x08000000;
        var deckArtOffset = profile.DeckTable - romBase + GbaS3DRiderTexturePage.PartEntryBytes + 4;
        var original = rom.AsSpan(deckArtOffset, 4).ToArray();
        rom.AsSpan(deckArtOffset, 4).Clear();
        Assert.NotNull(GbaS3DRiderTexturePage.TryBuildRider(rom));
        Assert.Null(GbaS3DRiderTexturePage.TryBuildRider(rom, 1));
        original.CopyTo(rom, deckArtOffset);

        var options = BinaryPrimitives.ReadInt32LittleEndian(rom.AsSpan(profile.SlotTable - romBase + profile.ProSlot * 4)) - romBase;
        var outfit = BinaryPrimitives.ReadInt32LittleEndian(rom.AsSpan(options + GbaS3DRiderTexturePage.OptionRecordBytes)) - romBase;
        BinaryPrimitives.WriteInt32LittleEndian(rom.AsSpan(outfit + 8), romBase + rom.Length - 2);
        Assert.Null(GbaS3DRiderTexturePage.TryBuildRider(rom, 1));
    }

    [CorpusTheory]
    [InlineData(3, -4, 92, -12)]   // Frames 62–97.
    [InlineData(192, 14, 116, 18)] // Only frame 5676.
    public void TheClipStartsAtItsOwnOriginalPose(int clip, int x, int y, int z)
    {
        var document = LoadThugClip(clip);
        // Vertex 8 of the animated body is the first corner of native material 0.
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives, p => p.Name == "m000");
        var first = primitive.Vertices[0].Position;
        Assert.Equal(new Vector3(x, y, z), first);
        if (clip == 192)
        {
            Assert.Empty(document.Animations);
            return;
        }
        var track = Assert.Single(document.Animations).MorphChannel!;
        var lastKey = (track.KeyCount - 1) * track.TargetCount;
        var target = Array.IndexOf(track.Weights, 1f, lastKey) - lastKey;
        Assert.InRange(target, 0, track.TargetCount - 1);
        Assert.Equal(new Vector3(12, 126, -6), first + primitive.MorphTargets![target].PositionDeltas[0]);
    }

    [CorpusFact]
    public void AFoldedFaceThatOpensDuringTheClipRetainsItsCorners()
    {
        var document = LoadThugClip(24);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives, p => p.Name == "m001");
        // Body indices 13, 15, 14 are collinear in frame 531 and form a triangle in frame 532.
        var triangle = Assert.Single(Enumerable.Range(0, primitive.TriangleCount), i =>
            primitive.Vertices[i * 3].Position == new Vector3(-8, 94, 14) &&
            primitive.Vertices[i * 3 + 1].Position == new Vector3(-6, 96, 12) &&
            primitive.Vertices[i * 3 + 2].Position == new Vector3(0, 102, 6));
        var track = Assert.Single(document.Animations).MorphChannel!;
        var target = Array.IndexOf(track.Weights, 1f, track.TargetCount, track.TargetCount) - track.TargetCount;
        Assert.InRange(target, 0, track.TargetCount - 1);
        var deltas = primitive.MorphTargets![target].PositionDeltas;
        Assert.Equal(new Vector3(-8, 94, 10), primitive.Vertices[triangle * 3].Position + deltas[triangle * 3]);
        Assert.Equal(new Vector3(-4, 96, 8), primitive.Vertices[triangle * 3 + 1].Position + deltas[triangle * 3 + 1]);
        Assert.Equal(new Vector3(0, 104, 4), primitive.Vertices[triangle * 3 + 2].Position + deltas[triangle * 3 + 2]);
    }

    private ModelDocument LoadThugClip(int clip)
    {
        var path = paths.FindSampleFiles("Tony Hawk's Underground (2003-10-27, GBA - Final)", "*.gba").SingleOrDefault();
        Assert.SkipWhen(path is null, "The THUG cartridge is unavailable.");
        var rom = File.ReadAllBytes(path);
        var pro = GbaS3DProRoster.Read(rom).First();
        var header = rom.AsSpan(pro.ModelOffset, GbaS3DModel.HeaderSize).ToArray();
        // The plain original header exposes every authored group, including the folded face in clip 24.
        var native = new GbaS3DNativeSource(header, rom);
        var document = ModelDocument.CreateNative(pro.Name, ModelSourceKind.GbaModel, native);
        Assert.True(GbaS3DAnimatedWriter.TryPopulate(document, native, clip));
        return document;
    }

    private static void CheckPixels(ModelDocument document, int body, int deck)
    {
        using var texture = Image.Load<Rgba32>(Assert.Single(document.Textures).PngBytes!);
        // Original part 0 at (0,0) and part 5 at (43,0), read from each option's RLE page and BGR555 palette.
        Assert.Equal(ToColor(body), texture[0, 0]);
        Assert.Equal(ToColor(deck), texture[43, 0]);
    }

    private static Rgba32 ToColor(int bgr555)
    {
        static byte Expand(int value) => (byte)((value << 3) | (value >> 2));
        return new Rgba32(Expand(bgr555 & 31), Expand((bgr555 >> 5) & 31), Expand((bgr555 >> 10) & 31));
    }
}

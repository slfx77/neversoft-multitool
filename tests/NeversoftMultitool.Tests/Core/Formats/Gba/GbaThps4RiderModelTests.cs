using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins THPS4 GBA's <c>S3D</c> version-6 model complex: the content-located
///     directory, the six models' census, and each identity that closes the
///     format. Every number was derived by closure arithmetic or read out of a
///     live capture (see <see cref="GbaThps4RiderModel" />) — a change means the
///     locator regressed, not that the ROM did.
/// </summary>
public sealed class GbaThps4RiderModelTests(TestPaths paths)
{
    private string? RomPath => paths.FindSampleFile(
        "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "Tony Hawk's Pro Skater 4 (USA, Europe).gba");

    private byte[]? LoadRom()
    {
        var path = RomPath;
        return path == null ? null : File.ReadAllBytes(path);
    }

    [Fact]
    public void LocatesTheSixModelDirectoryByContent()
    {
        var rom = LoadRom();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");

        var complex = GbaThps4RiderModel.TryLocate(rom);
        Assert.NotNull(complex);
        Assert.Equal(0x0C198C, complex.DirectoryOffset);
        Assert.Equal(6, complex.Models.Count);

        // {pointer, compressed} per record — the rider is raw, the other five LZ77.
        (uint Pointer, bool Compressed)[] expected =
        [
            (0x080C8550, false), (0x0828B908, true), (0x0828D110, true),
            (0x0828D930, true), (0x0828F008, true), (0x08290B60, true)
        ];
        Assert.Equal(expected, complex.Models.Select(m => (m.Pointer, m.Compressed)).ToArray());
    }

    [Fact]
    public void EveryModelClosesItsFrameLayoutAndFaceSlices()
    {
        var rom = LoadRom();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");
        var complex = GbaThps4RiderModel.TryLocate(rom)!;

        // stride / frames / ticks / clips / physical faces / part vertex counts / part face counts
        (int Stride, int Frames, int Ticks, int Clips, int Faces, int[] Verts, int[] FaceCounts)[] census =
        [
            (308, 5844, 22001, 202, 267, [93, 24, 24], [166, 45, 28]),
            (424, 26, 50, 1, 243, [115, 24], [215, 28]),
            (328, 1, 2, 0, 196, [108], [196]),
            (412, 25, 49, 1, 235, [112, 24], [207, 28]),
            (412, 49, 51, 1, 247, [112, 24], [207, 40]),
            (76, 1, 2, 0, 40, [24], [40])
        ];

        for (var i = 0; i < census.Length; i++)
        {
            var model = complex.Models[i];
            var row = census[i];
            Assert.Equal(
                (row.Stride, row.Frames, row.Ticks, row.Clips, row.Faces),
                (model.FrameStride, model.FrameCount, model.TickCount, model.ClipCount, model.PhysicalFaceCount));
            Assert.Equal(row.Verts, model.Parts.Select(p => p.VertexCount).ToArray());
            Assert.Equal(row.FaceCounts, model.Parts.Select(p => p.FaceCount).ToArray());

            // The header states the layout its own sizes imply, and the face bank
            // always begins one header past the tag.
            Assert.Equal(GbaThps4RiderModel.HeaderSize, model.FaceBankOffset);
            Assert.Equal(model.ClipTableOffset, model.RemapOffset + 2 * model.TickCount);

            // Each part's faces index exactly that part's own vertices.
            foreach (var group in GbaThps4RiderModel.ReadFaces(model).GroupBy(f => f.Part))
            {
                var part = model.Parts[group.Key];
                var used = group.SelectMany(f => new[] { f.V0, f.V1, f.V2 }).ToHashSet();
                Assert.Equal(part.VertexCount, used.Count);
                Assert.Equal(part.VertexCount - 1, used.Max());
            }

            // Every remap entry is a real frame, and the clips reach the last one.
            var maxFrame = 0;
            for (var tick = 0; tick < model.TickCount; tick++)
            {
                var frame = GbaThps4RiderModel.FrameForTick(model, tick);
                Assert.InRange(frame, 0, model.FrameCount - 1);
                maxFrame = Math.Max(maxFrame, frame);
            }

            Assert.Equal(model.FrameCount - 1, maxFrame);
        }

        // Only the rider leaves faces the per-part counts do not claim.
        Assert.Equal(28, complex.Rider.UnclaimedFaceCount);
        Assert.All(complex.Models.Skip(1), m => Assert.Equal(0, m.UnclaimedFaceCount));
    }

    /// <summary>
    ///     The rider's frame: a 4-byte header, part 0's 93 vertices in 96 slots,
    ///     then the head's and the deck's 8-byte rigid records. The padding slots
    ///     are zero in every frame, which is what fixes the header size — under any
    ///     other size that nine-byte run lands on no slot boundary.
    /// </summary>
    [Fact]
    public void TheRidersFrameIsAHeaderThenVerticesThenRigidRecords()
    {
        var rom = LoadRom();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");
        var rider = GbaThps4RiderModel.TryLocate(rom)!.Rider;

        Assert.Equal([4, 292, 300], rider.Parts.Select(p => p.FrameOffset).ToArray());
        Assert.Equal([0, 0xCD0, 0xD18], rider.Parts.Select(p => p.StaticOffset).ToArray());
        Assert.False(rider.Parts[0].IsStatic);
        Assert.True(rider.Parts[1].IsStatic);
        Assert.True(rider.Parts[2].IsStatic);

        for (var frame = 0; frame < rider.FrameCount; frame += 97)
        {
            var body = GbaThps4RiderModel.ReadPartVertices(rider, 0, frame);
            Assert.Equal(93, body.Length);

            // Slots 93/94/95 — the ceil4 padding — are zero.
            var at = rider.PoseOffset + frame * rider.FrameStride + 4 + 93 * 3;
            Assert.All(Enumerable.Range(0, 9), i => Assert.Equal(0, rider.Data[at + i]));
        }

        // A static part poses by translation; its rotation is exposed, never applied.
        var head = GbaThps4RiderModel.ReadRigidPose(rider, 1, 2963);
        Assert.NotNull(head);
        Assert.Equal((-3, -21, 36), (head.Value.X, head.Value.Y, head.Value.Z));
        Assert.Equal(0x1DAC87BEu, head.Value.RawRotation);
        Assert.Null(GbaThps4RiderModel.ReadRigidPose(rider, 0, 0));

        // The payload is 30 bits wide in every frame of every rigid part, and the
        // first 10-bit field stays inside +-256 while the others do not: the shape
        // an Euler triple with its pitch in the middle would have. The convention
        // itself is NOT established (see GbaThps4RiderModel), so nothing uses it.
        var wide = 0;
        for (var frame = 0; frame < rider.FrameCount; frame++)
        {
            for (var part = 1; part <= 2; part++)
            {
                var pose = GbaThps4RiderModel.ReadRigidPose(rider, part, frame)!.Value;
                Assert.Equal(0u, pose.RawRotation >> 30);
                var (a, _, _) = pose.RotationFields;
                Assert.InRange(a, -256, 256);
                if (Math.Abs(pose.RotationFields.B) > 256 || Math.Abs(pose.RotationFields.C) > 256)
                {
                    wide++;
                }
            }
        }

        Assert.True(wide > 0, "the outer fields should use the full range the first one does not");
    }

    /// <summary>
    ///     Two facts that tie this cart to THPS3's shipped rider: the deck is the
    ///     same 24 vertices byte for byte, and model 1's counts are THPS3's own
    ///     mesh header. Both are cross-cart, so neither can be an artefact of this
    ///     reader.
    /// </summary>
    [CorpusFact]
    public void TheDeckAndModelOneAreThps3sOwnGeometry()
    {
        var rom = LoadRom();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");
        var thps3Path = paths.FindSampleFile(
            "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "Tony Hawk's Pro Skater 3 (USA, Europe).gba");
        Assert.SkipWhen(thps3Path == null, "THPS3 GBA ROM sample not available");
        var thps3 = File.ReadAllBytes(thps3Path);

        var complex = GbaThps4RiderModel.TryLocate(rom)!;
        var deck = GbaThps4RiderModel.ReadPartVertices(complex.Rider, 2, 0);
        var thps3Model = GbaThps3RiderModel.TryLocate(thps3)!;
        var thps3Deck = GbaThps3RiderModel.ReadDeckVertices(thps3, thps3Model);
        Assert.Equal(thps3Deck.Length, deck.Length);
        for (var i = 0; i < deck.Length; i++)
        {
            Assert.Equal(thps3Deck[i], deck[i]);
        }

        // THPS3's rider mesh header is 115/24 vertices and 215/28 faces.
        Assert.Equal([115, 24], complex.Models[1].Parts.Select(p => p.VertexCount).ToArray());
        Assert.Equal([215, 28], complex.Models[1].Parts.Select(p => p.FaceCount).ToArray());
        Assert.Equal(
            (thps3Model.Rider.Part0Verts, thps3Model.Rider.Part1Verts),
            (complex.Models[1].Parts[0].VertexCount, complex.Models[1].Parts[1].VertexCount));
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)", "Tony Hawk's Pro Skater 2 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "Tony Hawk's Pro Skater 3 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk's Underground (USA, Europe).gba")]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "Tony Hawk's Underground 2 (USA, Europe).gba")]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "Tony Hawk's American Sk8land (USA).gba")]
    [InlineData("Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)", "Tony Hawk's Downhill Jam (USA).gba")]
    public void OtherCartsDoNotClaimTheS3DVersionSixComplex(string build, string file)
    {
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path == null, $"{build} ROM sample not available");
        Assert.Null(GbaThps4RiderModel.TryLocate(File.ReadAllBytes(path)));
    }
}
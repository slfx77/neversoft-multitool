using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the <c>S3D</c> version-11 models of THUG, THUG2 and American Sk8land:
///     the closure ladder that locates them, the per-cart census, and the export.
///     Every number was derived by closure arithmetic (see <see cref="GbaS3DModel" />).
/// </summary>
public sealed class GbaS3DModelTests(TestPaths paths)
{
    private byte[]? Thug => Load(
        "Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk's Underground (USA, Europe).gba");

    private byte[]? Load(string build, string file)
    {
        var path = paths.FindSampleFile(build, file);
        return path == null ? null : File.ReadAllBytes(path);
    }

    /// <summary>
    ///     Per cart: model count, then each model's
    ///     (offset, parts, vertices, faces, frames, stride, clips, totalBytes).
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)",
        "Tony Hawk's Underground (USA, Europe).gba", 9, 0x4A53C4, 4, 218, 300, 5816, 352, 202, 2052136)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)",
        "Tony Hawk's Underground 2 (USA, Europe).gba", 4, 0x47A0BC, 7, 245, 365, 4968, 388, 193, 1933304)]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)",
        "Tony Hawk's American Sk8land (USA).gba", 4, 0x4135E4, 4, 218, 300, 5816, 352, 202, 2052136)]
    public void EachCartsModelsCloseAndTheRiderMatchesItsCensus(
        string build, string file, int expectedModels,
        int riderOffset, int parts, int vertices, int faces, int frames, int stride, int clips, int total)
    {
        var rom = Load(build, file);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var models = GbaS3DModel.FindModels(rom);
        Assert.Equal(expectedModels, models.Count);

        var rider = Assert.Single(models, m => m.Offset == riderOffset);
        Assert.Equal(
            (parts, vertices, faces, frames, stride, clips, total),
            (rider.Parts.Count, rider.VertexCount, rider.FaceCount, rider.FrameCount,
                rider.FrameStride, rider.ClipCount, rider.TotalBytes));

        // Exactly one part is animated; the rest carry a static block.
        Assert.Equal(1, models.Sum(m => m.Parts.Count(p => !p.IsStatic)) / models.Count);
        foreach (var model in models)
        {
            Assert.Equal(1, model.Parts.Count(p => !p.IsStatic));

            // Faces index their own part, and the top index is touched.
            foreach (var group in GbaS3DModel.ReadFaces(model).GroupBy(f => f.Part))
            {
                var part = model.Parts[group.Key];
                var corners = group.SelectMany(f => new[] { f.V0, f.V1, f.V2 }).ToList();
                Assert.Equal(0, corners.Min());
                Assert.Equal(part.VertexCount - 1, corners.Max());
            }

            // Clips partition the pool exactly and none is empty.
            var position = 0;
            foreach (var clip in GbaS3DModel.ReadClips(model))
            {
                Assert.Equal(position, clip.FrameStart);
                Assert.True(clip.FrameCount > 0);
                position += clip.FrameCount;
            }

            Assert.Equal(model.FrameCount, position);
        }
    }

    /// <summary>
    ///     The ladder identifies the format without the tag. Re-running it with the
    ///     magic removed must accept exactly the tagged records — the rung that
    ///     discriminates is the per-part index closure.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk's Underground (USA, Europe).gba")]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "Tony Hawk's Underground 2 (USA, Europe).gba")]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "Tony Hawk's American Sk8land (USA).gba")]
    public void EveryAcceptedRecordCarriesTheTag(string build, string file)
    {
        var rom = Load(build, file);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        Assert.All(GbaS3DModel.FindModels(rom), model =>
            Assert.Equal("S3D", Encoding.ASCII.GetString(rom.AsSpan(model.Offset, 3))));
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)", "Tony Hawk's Pro Skater 2 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "Tony Hawk's Pro Skater 3 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "Tony Hawk's Pro Skater 4 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)", "Tony Hawk's Downhill Jam (USA).gba")]
    public void TheEarlierCartsDoNotClaimThisGeneration(string build, string file)
    {
        var rom = Load(build, file);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
        Assert.Empty(GbaS3DModel.FindModels(rom));
    }

    /// <summary>
    ///     Two cross-generation identities that no reader could fake: THUG and
    ///     Sk8land ship the same rider byte for byte, and its 24-vertex part is
    ///     THPS3's skateboard deck.
    /// </summary>
    [CorpusFact]
    public void TheRiderIsSharedAndUsesTheThps3Deck()
    {
        var thug = Thug;
        var sk8 = Load(
            "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "Tony Hawk's American Sk8land (USA).gba");
        var thps3 = Load(
            "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "Tony Hawk's Pro Skater 3 (USA, Europe).gba");
        Assert.SkipWhen(thug == null || sk8 == null || thps3 == null, "GBA ROM samples not available");

        var thugRider = GbaS3DModel.FindModels(thug).Single(m => m.Offset == 0x4A53C4);
        var sk8Rider = GbaS3DModel.FindModels(sk8).Single(m => m.Offset == 0x4135E4);
        Assert.Equal(thugRider.TotalBytes, sk8Rider.TotalBytes);
        Assert.True(
            thug.AsSpan(thugRider.Offset, thugRider.TotalBytes)
                .SequenceEqual(sk8.AsSpan(sk8Rider.Offset, sk8Rider.TotalBytes)),
            "THUG and Sk8land should ship the same rider byte for byte");

        // Part 2 is 24 vertices and is THPS3's deck.
        var deck = GbaS3DModel.ReadPartVertices(thugRider, 2, 0);
        var thps3Model = GbaThps3RiderModel.TryLocate(thps3)!;
        var thps3Deck = GbaThps3RiderModel.ReadDeckVertices(thps3, thps3Model);
        Assert.Equal(24, deck.Length);
        Assert.Equal(thps3Deck.Length, deck.Length);
        for (var i = 0; i < deck.Length; i++)
        {
            Assert.Equal(thps3Deck[i], deck[i]);
        }
    }

    /// <summary>
    ///     Part 3 is the shopping cart: parked at one translation for all but the
    ///     last five clips, which pose the skater riding it. Pinned because the
    ///     export deliberately keeps it — no field in the file gates its drawing.
    /// </summary>
    [CorpusFact]
    public void TheCartIsParkedExceptInTheFiveClipsThatRideIt()
    {
        var rom = Thug;
        Assert.SkipWhen(rom == null, "THUG GBA ROM sample not available");
        var rider = GbaS3DModel.FindModels(rom).Single(m => m.Offset == 0x4A53C4);

        // Colours 142/143 belong to the cart alone.
        var faces = GbaS3DModel.ReadFaces(rider);
        Assert.All(faces.Where(f => f.Material is 142 or 143), f => Assert.Equal(3, f.Part));
        Assert.Equal(34, faces.Count(f => f.Part == 3));
        Assert.All(faces.Where(f => f.Part == 3), f => Assert.Contains(f.Material, (byte[])[142, 143]));

        var moved = Enumerable.Range(0, rider.FrameCount)
            .Where(f => !(GbaS3DModel.ReadRigidPose(rider, 3, f) is { X: -1, Y: -3, Z: 0 }))
            .ToList();
        Assert.Equal(133, moved.Count);

        // The frames that lift it clear (z = 21) are exactly the last five clips.
        var lifted = Enumerable.Range(0, rider.FrameCount)
            .Where(f => GbaS3DModel.ReadRigidPose(rider, 3, f)!.Value.Z == 21)
            .ToList();
        Assert.Equal(105, lifted.Count);
        Assert.Equal(Enumerable.Range(5711, 105), lifted);

        var clips = GbaS3DModel.ReadClips(rider);
        var riding = clips
            .Where(c => lifted.Contains(c.FrameStart))
            .Select(c => c.Index)
            .ToList();
        Assert.Equal([197, 198, 199, 200, 201], riding);
        Assert.Equal(202, clips.Count);

        // The rigid record's last byte does not distinguish the parked frames — it
        // reads 15 inside the riding clips exactly as it does outside them — which
        // is why the export keeps the cart rather than hiding it.
        Assert.All(lifted, f =>
            Assert.Equal(15, GbaS3DModel.ReadRigidPose(rider, 3, f)!.Value.RawRotation[4]));
        Assert.Equal(
            5809,
            Enumerable.Range(0, rider.FrameCount)
                .Count(f => GbaS3DModel.ReadRigidPose(rider, 3, f)!.Value.RawRotation[4] == 15));
    }

    [CorpusFact]
    public void TheRiderConvertsStaticallyAndPerClip()
    {
        var rom = Thug;
        Assert.SkipWhen(rom == null, "THUG GBA ROM sample not available");
        var rider = GbaS3DModel.FindModels(rom).Single(m => m.Offset == 0x4A53C4);
        var record = rom.AsSpan(rider.Offset, GbaS3DModel.HeaderSize).ToArray();
        var native = new GbaS3DNativeSource(record, rom);

        var document = ModelDocument.CreateNative("00_rider", ModelSourceKind.GbaModel, native);
        GbaS3DGeometryWriter.Populate(document, native);
        Assert.Equal(300, document.TriangleCount);
        // The rider wears its rebuilt page now, so nothing is a diagnostic colour.
        Assert.All(document.Materials, m => Assert.DoesNotContain("_debug", m.Name, StringComparison.Ordinal));
        Assert.Empty(document.Animations);
        Assert.All(document.Meshes.SelectMany(m => m.Primitives).SelectMany(p => p.Vertices), v =>
        {
            Assert.InRange(v.TexCoord.X, 0f, 1f);
            Assert.InRange(v.TexCoord.Y, 0f, 1f);
        });

        var animated = ModelDocument.CreateNative("00_rider", ModelSourceKind.GbaModel, native);
        Assert.True(GbaS3DAnimatedWriter.TryPopulate(animated, native, 3));
        var animation = Assert.Single(animated.Animations);
        Assert.Equal("anim_3", animation.Name);
        Assert.Equal(300, animated.TriangleCount);
        Assert.Equal(
            GbaS3DModel.ReadClips(rider)[3].FrameCount, animation.MorphChannel!.Times.Length);

        // Fail-closed on a clip this model does not have.
        var beyond = ModelDocument.CreateNative("00_rider", ModelSourceKind.GbaModel, native);
        Assert.False(GbaS3DAnimatedWriter.TryPopulate(beyond, native, 9999));
        Assert.Empty(beyond.Meshes);
    }

    [CorpusFact]
    public void TheCarveEmitsEveryModelAndTheParserRoutesThem()
    {
        var romPath = paths.FindSampleFile(
            "Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk's Underground (USA, Europe).gba");
        Assert.SkipWhen(romPath == null, "THUG GBA ROM sample not available");

        using var temp = new TempDirectory();
        GbaLevelCarver.ExtractFiles(romPath, temp.Path);
        var models = Directory.GetFiles(Path.Combine(temp.Path, "models"), "*.chr.gba");
        Assert.Equal(26, models.Length);
        Assert.Equal(9, models.Count(m => new FileInfo(m).Length == GbaS3DModel.HeaderSize));
        Assert.Equal(17, models.Count(m => new FileInfo(m).Length == GbaS3DProRoster.RecordSize));
        Assert.Contains(models, m => Path.GetFileName(m) == "00_rider.chr.gba");

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(Path.Combine(temp.Path, "models", "00_rider.chr.gba")),
            FileName = "00_rider.chr.gba",
            OutputStem = "00_rider",
            SourceKind = ModelSourceKind.GbaModel,
            GbaAnimationIndices = [3]
        });
        Assert.Single(document.Animations);
        Assert.Equal(300, document.TriangleCount);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-gba-s3d-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}

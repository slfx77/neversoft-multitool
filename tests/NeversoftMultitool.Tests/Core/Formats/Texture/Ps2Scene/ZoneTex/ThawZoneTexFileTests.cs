using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2Scene.ZoneTex;

/// <summary>
///     Conditional integration tests for the THAW PS2 zone .tex decoder.
///     Reads Hollywood's original texture member from the retail PAK or a previously
///     extracted diagnostic sample.
/// </summary>
public class ThawZoneTexFileTests(TestPaths paths)
{
    [Fact]
    public void DecodeFromHeaderEntries_RepeatedOwnerChecksumDoesNotReadUploads()
    {
        var data = BuildSingleOwnerTexture();
        var owner = Assert.Single(ThawZoneTexFile.ParseHeaderEntries(data));
        var invalidFirst = owner with { DataSize = 0 };

        var textures = ThawZoneTexFile.DecodeFromHeaderEntries(data, new UnexpectedUploads(), [invalidFirst, owner]);

        var texture = Assert.Single(textures);
        Assert.Equal(owner.Checksum, texture.Checksum);
        Assert.Equal([10, 20, 30, 255], texture.Pixels);
    }

    [Fact]
    public void DecodeFromHeaderEntries_MissingTextureUsesUploadAndRetainsHeaderOrder()
    {
        var data = BuildSingleOwnerTexture();
        var owner = Assert.Single(ThawZoneTexFile.ParseHeaderEntries(data));
        var missing = owner with { Checksum = 2, DataSize = 0, Tex0 = 1UL | (1UL << 14) };
        ThawZoneTexFile.VramUpload[] uploads = [new(1, 1, Ps2TexPixelDecoder.PSMCT32, 1, 1, [3, 4, 5, 128])];

        var textures = ThawZoneTexFile.DecodeFromHeaderEntries(data, uploads, [missing, owner, missing]);

        Assert.Collection(textures,
            fromUpload =>
            {
                Assert.Equal(missing.Checksum, fromUpload.Checksum);
                Assert.Equal([3, 4, 5, 255], fromUpload.Pixels);
            },
            fromOwner =>
            {
                Assert.Equal(owner.Checksum, fromOwner.Checksum);
                Assert.Equal([10, 20, 30, 255], fromOwner.Pixels);
            });
    }

    private static byte[] BuildSingleOwnerTexture()
    {
        const int dmaStart = 0x50; // 0x10-byte header and one 0x40-byte record.
        const int pixelStart = 0x70;
        var data = new byte[pixelStart + 4];
        BitConverter.TryWriteBytes(data.AsSpan(4), 1);
        BitConverter.TryWriteBytes(data.AsSpan(8), dmaStart);
        BitConverter.TryWriteBytes(data.AsSpan(12), pixelStart);
        BitConverter.TryWriteBytes(data.AsSpan(0x10), 1u); // Checksum.
        BitConverter.TryWriteBytes(data.AsSpan(0x10 + 0x2C), 4u); // One CT32 pixel.
        BitConverter.TryWriteBytes(data.AsSpan(dmaStart), 0x10000006u);
        data[dmaStart + 16] = 1;
        data[dmaStart + 24] = 0x0E;
        ReadOnlySpan<byte> pixel = [10, 20, 30, 128];
        pixel.CopyTo(data.AsSpan(pixelStart));
        return data;
    }

    [Fact]
    public void NativeTextureUsesResolvedMemberAndRetainsFullGsAlpha()
    {
        var main = BuildSingleOwnerTexture();
        var other = (byte[])main.Clone();
        main[^1] = 0;
        other[^1] = 211;
        Array.Resize(ref main, 512);
        Array.Resize(ref other, 512);
        ZoneTextureCatalog.ZoneTexSource[] sources =
        [
            new("first.stex", main, true),
            new("second.stex", other, false)
        ];
        Assert.True(ZoneTextureCatalog.TryBuild(sources, out var catalog, retainNativeTextures: true));
        Assert.NotNull(catalog);
        var first = catalog.ResolveNativeTexture(catalog.ResolveTex0(0, "first.stex"), null);
        var secondResolution = catalog.ResolveTex0(0, "second.stex");
        var second = catalog.ResolveNativeTexture(secondResolution, null);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal([10, 20, 30, 0], first.Rgba);
        Assert.Equal([10, 20, 30, 211], second.Rgba);
        Assert.Same(second, catalog.ResolveNativeTexture(secondResolution, 0x6464));
        Assert.Null(catalog.ResolveNativeTexture(secondResolution with { SourceLabel = "first.stex" }, null));
    }

    [Fact]
    public void NativeTextureReadsAuthoredMipPixelsAndEndsAtRecordBoundary()
    {
        var data = BuildSingleOwnerTexture();
        Array.Resize(ref data, 512);
        const ulong tex0 = 2UL << 26; // CT32, 4x1.
        BitConverter.TryWriteBytes(data.AsSpan(0x18), 2u);
        BitConverter.TryWriteBytes(data.AsSpan(0x20), tex0);
        BitConverter.TryWriteBytes(data.AsSpan(0x3C), 28u);
        BitConverter.TryWriteBytes(data.AsSpan(0x4C), 16u << 12);
        data.AsSpan(0x70, 16).Fill(12);
        data.AsSpan(0x80, 8).Fill(96);
        data.AsSpan(0x88, 4).Fill(192);
        ZoneTextureCatalog.ZoneTexSource[] sources = [new("scene.stex", data, true)];
        Assert.True(ZoneTextureCatalog.TryBuild(sources, out var catalog, retainNativeTextures: true));
        Assert.NotNull(catalog);
        var image = catalog.ResolveNativeTexture(catalog.ResolveTex0(tex0), null);
        Assert.NotNull(image);
        Assert.Equal(12, image.Rgba[0]);
        Assert.Equal([96, 192], image.Mipmaps.Select(static mip => (int)mip.Rgba[0]));

        BitConverter.TryWriteBytes(data.AsSpan(0x3C), 25u);
        Assert.True(ZoneTextureCatalog.TryBuild(sources, out var truncated, retainNativeTextures: true));
        Assert.NotNull(truncated);
        var incomplete = truncated.ResolveNativeTexture(truncated.ResolveTex0(tex0), null);
        Assert.NotNull(incomplete);
        Assert.Single(incomplete.Mipmaps);
    }

    [Fact]
    public void IdenticalChecksumsInsideOneMemberReadTheChosenTex0Header()
    {
        var single = BuildSingleOwnerTexture();
        var data = new byte[512];
        single.AsSpan(0, 0x50).CopyTo(data);
        single.AsSpan(0x10, 0x40).CopyTo(data.AsSpan(0x50));
        single.AsSpan(0x50).CopyTo(data.AsSpan(0x90));
        BitConverter.TryWriteBytes(data.AsSpan(4), 2);
        BitConverter.TryWriteBytes(data.AsSpan(8), 0x90);
        BitConverter.TryWriteBytes(data.AsSpan(12), 0xB0);
        BitConverter.TryWriteBytes(data.AsSpan(0x60), 1UL);
        BitConverter.TryWriteBytes(data.AsSpan(0x78), 4u);
        data.AsSpan(0xB4, 4).Fill(211);
        ZoneTextureCatalog.ZoneTexSource[] sources = [new("scene.stex", data, true)];
        Assert.True(ZoneTextureCatalog.TryBuild(sources, out var catalog, retainNativeTextures: true));
        Assert.NotNull(catalog);
        var first = catalog.ResolveTex0(0);
        var second = catalog.ResolveTex0(1);
        Assert.Equal(first.Checksum, second.Checksum);
        Assert.Equal([10, 20, 30, 128], catalog.ResolveNativeTexture(first, null)?.Rgba);
        Assert.Equal([211, 211, 211, 211], catalog.ResolveNativeTexture(second, null)?.Rgba);
    }

    private sealed class UnexpectedUploads : IReadOnlyList<ThawZoneTexFile.VramUpload>
    {
        public int Count => throw new InvalidOperationException("Owner pixels should resolve all requested textures.");
        public ThawZoneTexFile.VramUpload this[int index] => throw new InvalidOperationException();
        public IEnumerator<ThawZoneTexFile.VramUpload> GetEnumerator() => throw new InvalidOperationException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void BuildMappings_EnumeratesKnownTex0ValuesOnce_AndPreservesDecodedTexture()
    {
        const ulong tex0 = 1UL | (1UL << 14);
        const uint checksum = 0x12345678;
        var enumerations = 0;
        ThawZoneTexFile.VramUpload[] uploads =
        [
            new(1, 1, Ps2TexPixelDecoder.PSMCT32, 1, 1, [12, 34, 56, 128])
        ];
        var checksumMap = new Dictionary<(uint Tbp, uint Cbp), uint> { [(1, 0)] = checksum };

        var (textures, mappings) = ThawZoneTexFile.BuildMappings(uploads, EnumerateOnce(), checksumMap);

        Assert.Equal(1, enumerations);
        Assert.Equal(checksum, Assert.Single(mappings).Value);
        Assert.Equal((0u, 1u, 0u), Assert.Single(mappings).Key);
        var texture = Assert.Single(textures).Value;
        Assert.Equal(checksum, texture.Checksum);
        Assert.Equal((1, 1), (texture.Width, texture.Height));
        Assert.Equal([12, 34, 56, 255], texture.Pixels);
        return;

        IEnumerable<ulong> EnumerateOnce()
        {
            if (++enumerations != 1)
            {
                throw new InvalidOperationException("TEX0 values were enumerated more than once");
            }

            yield return tex0;
        }
    }

    private static string? FindZoneTexFile()
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 10; i++)
        {
            var testOutputDir = Path.Combine(dir, "TestOutput");
            if (Directory.Exists(testOutputDir))
            {
                var candidate = Directory.EnumerateFiles(testOutputDir, "0009BF70.tex", SearchOption.AllDirectories)
                    .OrderBy(static path => path.Length)
                    .FirstOrDefault();
                if (candidate != null)
                {
                    return candidate;
                }
            }

            // Stop at the drive root (GetDirectoryName returns null there) —
            // shallow checkouts hit it before the 10-level budget runs out.
            var parent = Path.GetDirectoryName(dir);
            if (parent == null)
            {
                return null;
            }

            dir = parent;
        }

        return null;
    }

    private byte[] LoadZoneTexData()
    {
        var pak = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_ho.pak.ps2");
        if (pak is not null)
        {
            using var archive = ArchiveFileSystem.TryOpen(pak);
            Assert.NotNull(archive);
            var member = archive.FindByPath("0009CFF0.tex");
            Assert.NotNull(member);
            return archive.ReadEntry(member);
        }

        var diagnostic = FindZoneTexFile();
        Assert.SkipWhen(diagnostic is null, "THAW PS2 Hollywood PAK and extracted diagnostic sample are unavailable.");
        return File.ReadAllBytes(diagnostic);
    }

    private static List<ThawZoneTexFile.ZoneTexHeaderEntry> GetRepresentativeEntries(
        List<ThawZoneTexFile.ZoneTexHeaderEntry> entries)
    {
        var firstEntry = entries[0];
        var psmt8Entry = entries.First(entry => ((entry.Tex0 >> 20) & 0x3F) == Ps2TexPixelDecoder.PSMT8);
        var psmct32Entry = entries.First(entry => ((entry.Tex0 >> 20) & 0x3F) == Ps2TexPixelDecoder.PSMCT32);
        var latePsmt4Entry = entries.Last(entry =>
            ((entry.Tex0 >> 20) & 0x3F) == Ps2TexPixelDecoder.PSMT4 &&
            entry.Checksum != firstEntry.Checksum);

        return new[] { firstEntry, psmt8Entry, psmct32Entry, latePsmt4Entry }
            .DistinctBy(static entry => entry.Checksum)
            .ToList();
    }

    private static void AssertEquivalentTextures(
        Dictionary<uint, Ps2Texture> expectedByChecksum,
        Dictionary<uint, Ps2Texture> actualByChecksum,
        IEnumerable<ThawZoneTexFile.ZoneTexHeaderEntry> entries)
    {
        foreach (var checksum in entries.Select(static entry => entry.Checksum))
        {
            Assert.True(expectedByChecksum.TryGetValue(checksum, out var expected),
                $"Missing expected texture 0x{checksum:X8}");
            Assert.True(actualByChecksum.TryGetValue(checksum, out var actual),
                $"Missing actual texture 0x{checksum:X8}");

            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.Equal(expected.Psm, actual.Psm);
            Assert.Equal(expected.Cpsm, actual.Cpsm);
            Assert.Equal(expected.Pixels, actual.Pixels);
        }
    }

    [CorpusFact]
    public void IsThawZoneTex_DetectsZoneTexFile()
    {
        var data = LoadZoneTexData();
        Assert.True(ThawZoneTexFile.IsThawZoneTex(data));
    }

    [Fact]
    public void IsThawZoneTex_RejectsStandardTexFile()
    {
        // A standard TEX v3 file header: version=3, numTextures=1
        var fakeData = new byte[0x200];
        BitConverter.TryWriteBytes(fakeData, (uint)3);
        Assert.False(ThawZoneTexFile.IsThawZoneTex(fakeData));
    }

    [CorpusFact]
    public void ParseHeaderEntries_DiscoverCorrectRecordCount()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);

        // z_ho zone .tex has 990 records (verified by Python diagnostic)
        Assert.Equal(990, entries.Count);
    }

    [CorpusFact]
    public void ParseHeaderEntries_RecordsHaveValidChecksums()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);

        // All checksums should be non-zero and > 0xFFFF (QbKey hashes)
        foreach (var checksum in entries.Select(static entry => entry.Checksum))
        {
            Assert.True(checksum > 0xFFFF,
                $"Record checksum 0x{checksum:X8} is suspiciously small");
        }
    }

    [CorpusFact]
    public void ParseHeaderEntries_PsmDistributionMatchesExpected()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);

        var psmCounts = entries.GroupBy(e => (uint)((e.Tex0 >> 20) & 0x3F))
            .ToDictionary(g => g.Key, g => g.Count());

        // Expected: 962 PSMT4, 27 PSMT8, 1 PSMCT32
        Assert.Equal(962, psmCounts.GetValueOrDefault(Ps2TexPixelDecoder.PSMT4));
        Assert.Equal(27, psmCounts.GetValueOrDefault(Ps2TexPixelDecoder.PSMT8));
        Assert.Equal(1, psmCounts.GetValueOrDefault(Ps2TexPixelDecoder.PSMCT32));
    }

    [CorpusFact]
    public void ParseHeaderEntries_RecordsHaveGroupChecksum()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);

        // ~20 distinct group checksums in z_ho
        var distinctGroups = entries.Select(e => e.GroupChecksum).Distinct().Count();
        Assert.True(distinctGroups is >= 10 and <= 30,
            $"Expected ~20 distinct group checksums, got {distinctGroups}");
    }

    [CorpusFact]
    public void ParseHeaderEntries_CumulativeOffsetSet()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);

        // For paletted textures, cumul_off should equal data_offset + pal_bytes
        // (except PSMCT32 edge case where data_offset=0)
        var palettedEntries = entries.Where(e =>
        {
            var psm = (uint)((e.Tex0 >> 20) & 0x3F);
            return psm is Ps2TexPixelDecoder.PSMT4 or Ps2TexPixelDecoder.PSMT8;
        }).ToList();

        foreach (var entry in palettedEntries)
        {
            Assert.Equal(entry.DataOffset + entry.PaletteBytes, entry.CumulativeOffset);
        }
    }

    [CorpusFact]
    public void DecodeAllFromFile_ProducesTexturesForAllUniqueChecksums()
    {
        var data = LoadZoneTexData();
        var textures = ThawZoneTexFile.DecodeAllFromFile(data);

        // 990 records with 137 shared data blocks = 853 unique data offsets
        // Should produce at least 800 unique textures
        Assert.True(textures.Count >= 800,
            $"Expected at least 800 unique textures, got {textures.Count}");
    }

    // DecodeAllFromFile_MatchesPreparedSourceDecode_ForRepresentativeEntries was removed
    // when the public decoder switched to the FUN_001e9ac0 owner-blob path. The legacy
    // DecodeFromHeaderDataSlots path was a heuristic that produced different (and visibly
    // broken) output, so a byte-exact comparison between the two no longer makes sense.

    [CorpusFact]
    public void DecodeAllFromFile_Psmct32TextureDecodes()
    {
        var data = LoadZoneTexData();
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var ct32Entry = entries.First(e => ((e.Tex0 >> 20) & 0x3F) == Ps2TexPixelDecoder.PSMCT32);

        var textures = ThawZoneTexFile.DecodeAllFromFile(data);
        var ct32Texture = textures.FirstOrDefault(t => t.Checksum == ct32Entry.Checksum);

        Assert.NotNull(ct32Texture);
        Assert.Equal(64, ct32Texture.Width);
        Assert.Equal(64, ct32Texture.Height);
        Assert.NotNull(ct32Texture.Pixels);
    }

    [CorpusFact]
    public void DecodeFromHeaderEntries_WithEmptyUploads_DerivesUploadsFromFileData()
    {
        var data = LoadZoneTexData();
        var uploads = ThawZoneTexFile.ParseVramUploads(data);
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var representativeEntries = GetRepresentativeEntries(entries);

        var derivedByChecksum = ThawZoneTexFile.DecodeFromHeaderEntries(data, [], representativeEntries)
            .ToDictionary(static texture => texture.Checksum);
        var explicitByChecksum = ThawZoneTexFile.DecodeFromHeaderEntries(data, uploads, representativeEntries)
            .ToDictionary(static texture => texture.Checksum);

        AssertEquivalentTextures(explicitByChecksum, derivedByChecksum, representativeEntries);
    }

    [CorpusFact]
    public void DecodeFromHeaderEntries_UploadsOnly_MatchesExplicitUploadSnapshotDecode()
    {
        var data = LoadZoneTexData();
        var uploads = ThawZoneTexFile.ParseVramUploads(data);
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var representativeEntries = GetRepresentativeEntries(entries);

        var uploadsOnlyByChecksum = ThawZoneTexFile.DecodeFromHeaderEntries(uploads, representativeEntries)
            .ToDictionary(static texture => texture.Checksum);
        var requests = ThawZoneTexTextureCache.BuildDecodeRequests(uploads, representativeEntries);
        var snapshotByChecksum = ThawZoneTexTextureCache.DecodeTextureCache(uploads, requests, null);

        AssertEquivalentTextures(snapshotByChecksum, uploadsOnlyByChecksum, representativeEntries);
    }
}

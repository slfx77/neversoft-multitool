using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Rle;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>
///     Authoring TIFFs shipped on disc (PG Wii 2,099; 8,531 corpus-wide with
///     THAW GC and THAW PC). 1,487 of PG Wii's 2,003 non-empty files are MIP
///     CHAINS, which ImageSharp cannot load in one <c>Image</c> — differently
///     sized pages throw "Images with different sizes are not supported", with
///     the default options, with an explicit TiffDecoder, and with
///     <c>MaxFrames = 2</c> alike. <see cref="TiffMipChain" /> sidesteps that by
///     retargeting the header's IFD pointer at one level and cutting that
///     level's chain link; TIFF offsets are absolute, so nothing else moves.
/// </summary>
public class TiffMipChainTests(TestPaths paths)
{
    private const string PgWiiBuild = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";

    [Fact]
    public void IsTiff_AcceptsBothByteOrdersAndRejectsOthers()
    {
        Assert.True(TiffMipChain.IsTiff([0x49, 0x49, 42, 0, 8, 0, 0, 0]));
        Assert.True(TiffMipChain.IsTiff([0x4D, 0x4D, 0, 42, 0, 0, 0, 8]));

        Assert.False(TiffMipChain.IsTiff([0x49, 0x49, 43, 0, 8, 0, 0, 0])); // wrong magic number
        Assert.False(TiffMipChain.IsTiff("BM\0\0\0\0\0\0"u8));
        Assert.False(TiffMipChain.IsTiff("II"u8));
        Assert.False(TiffMipChain.IsTiff(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void GetLevelOffsets_NonTiffOrTruncated_IsEmpty()
    {
        // The corpus also ships 96 zero-byte .tif files.
        Assert.Empty(TiffMipChain.GetLevelOffsets([]));
        Assert.Empty(TiffMipChain.GetLevelOffsets(new byte[4]));
        Assert.Empty(TiffMipChain.GetLevelOffsets("not a tiff at all"u8.ToArray()));
    }

    [Fact]
    public void BitmapFile_RecognizesTiffAsSelfDescribedStandardBitmap()
    {
        Assert.True(BitmapFile.IsTiffExtension("art.tif"));
        Assert.True(BitmapFile.IsTiffExtension("art.TIFF"));
        Assert.True(BitmapFile.IsStandardExtension("art.tif"));
        Assert.True(BitmapFile.IsSupportedExtension("art.tif"));
        // TIFF carries its own dimensions, so the width override must not apply.
        Assert.True(BitmapFile.HasSelfDescribedDimensions("art.tif"));
        Assert.False(BitmapFile.IsTiffExtension("art.tga"));
    }

    /// <summary>Authored unequal pages stay independent; a damaged lower strip does not discard the valid top export.</summary>
    /// <param name="littleEndian">The original TIFF byte order.</param>
    /// <param name="damagedLowerStrip">Whether the second page points outside the encoded input.</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void NeutralMipDecodePreservesPagesSourceAndPartialExport(bool littleEndian, bool damagedLowerStrip)
    {
        var bytes = TwoPageFixture(littleEndian, damagedLowerStrip);
        var original = bytes.ToArray();
        Assert.Equal(2, BitmapFile.GetStandardLevelCount(bytes, "authored.TIFF"));
        var top = BitmapFile.Convert(bytes, "authored.TIFF");
        Assert.True(top.Success, top.ErrorMessage);
        Assert.Equal((2, 2), (top.Width, top.Height));
        byte[] expectedTop = [20, 20, 20, 255, 40, 40, 40, 255, 60, 60, 60, 255, 80, 80, 80, 255];
        Assert.Equal(expectedTop, top.RgbaPixels);
        using (var input = new MemoryStream(bytes, writable: false))
        using (var legacy = TiffDecoder.Instance.Decode<Rgba32>(new DecoderOptions { MaxFrames = 1 }, input))
        {
            var oldPixels = new byte[16];
            legacy.CopyPixelDataTo(oldPixels);
            Assert.Equal(expectedTop, oldPixels);
        }
        if (!damagedLowerStrip)
        {
            var lower = BitmapFile.DecodeStandardLevel(bytes, "authored.TIFF", 1);
            Assert.Equal((1, 1), (lower.Width, lower.Height));
            Assert.Equal(new byte[] { 160, 160, 160, 255 }, lower.Pixels.ToArray());
        }
        var directory = Path.Combine(Path.GetTempPath(), "nmt-tiff-neutral-" + Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "authored.png");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var canceled = Assert.ThrowsAny<OperationCanceledException>(() => BitmapFile.SavePngWithMipLevels(
                top, bytes, "authored.TIFF", output, cancellation.Token));
            Assert.Equal(cancellation.Token, canceled.CancellationToken);
            Assert.False(Directory.Exists(directory));

            var count = BitmapFile.SavePngWithMipLevels(top, bytes, "authored.TIFF", output,
                TestContext.Current.CancellationToken);

            Assert.Equal(damagedLowerStrip ? 1 : 2, count);
            Assert.Equal(count, Directory.GetFiles(directory).Length);
            using var savedTop = Image.Load<Rgba32>(output);
            var savedPixels = new byte[16];
            savedTop.CopyPixelDataTo(savedPixels);
            Assert.Equal(expectedTop, savedPixels);
            if (!damagedLowerStrip)
            {
                using var savedLower = Image.Load<Rgba32>(Path.Combine(directory, "authored_mip1.png"));
                Assert.Equal((1, 1), (savedLower.Width, savedLower.Height));
                Assert.Equal(new Rgba32(160, 160, 160, 255), savedLower[0, 0]);
            }
            Assert.Equal(original, bytes);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static byte[] TwoPageFixture(bool littleEndian, bool damagedLowerStrip)
    {
        var bytes = new byte[241];
        bytes[0] = bytes[1] = littleEndian ? (byte)'I' : (byte)'M';
        Put16(bytes.AsSpan(2), 42, littleEndian);
        Put32(bytes.AsSpan(4), 8, littleEndian);
        Page(8, 2, 2, 236, 122);
        Page(122, 1, 1, damagedLowerStrip ? 341u : 240u, 0);
        bytes[236] = 20; bytes[237] = 40; bytes[238] = 60; bytes[239] = 80; bytes[240] = 160;
        return bytes;

        void Page(int offset, ushort width, ushort height, uint pixels, uint next)
        {
            Put16(bytes.AsSpan(offset), 9, littleEndian);
            ushort[] tags = [256, 257, 258, 259, 262, 273, 277, 278, 279];
            uint[] values = [width, height, 8, 1, 1, pixels, 1, height, (uint)(width * height)];
            for (var index = 0; index < tags.Length; index++)
            {
                var field = bytes.AsSpan(offset + 2 + index * 12, 12);
                Put16(field, tags[index], littleEndian);
                Put16(field[2..], tags[index] == 273 ? (ushort)4 : (ushort)3, littleEndian);
                Put32(field[4..], 1, littleEndian);
                if (tags[index] == 273) Put32(field[8..], values[index], littleEndian);
                else Put16(field[8..], (ushort)values[index], littleEndian);
            }
            Put32(bytes.AsSpan(offset + 110), next, littleEndian);
        }
    }

    private static void Put16(Span<byte> destination, ushort value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(destination, value);
        else BinaryPrimitives.WriteUInt16BigEndian(destination, value);
    }

    private static void Put32(Span<byte> destination, uint value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
        else BinaryPrimitives.WriteUInt32BigEndian(destination, value);
    }

    /// <summary>
    ///     A known five-level banner: every level decodes and the chain halves
    ///     exactly. The top level is legible "nixon" artwork — checked by eye,
    ///     because dimension arithmetic alone cannot tell a correct decode from
    ///     a scrambled one.
    /// </summary>
    [CorpusFact]
    public void RealMipChain_DecodesEveryLevelAndHalvesExactly()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = paths.FindSampleFile(PgWiiBuild, "Houses_Nixon.tif");
        Assert.SkipWhen(file == null, "Houses_Nixon.tif not present");

        var data = File.ReadAllBytes(file);
        Assert.Equal(5, TiffMipChain.GetLevelCount(data));
        Assert.Equal(5, BitmapFile.GetStandardLevelCount(data, "Houses_Nixon.tif"));

        var expected = new[] { (128, 128), (64, 64), (32, 32), (16, 16), (8, 8) };
        for (var level = 0; level < expected.Length; level++)
        {
            var image = BitmapFile.DecodeStandardLevel(data, "Houses_Nixon.tif", level);
            Assert.Equal(expected[level], (image.Width, image.Height));
        }
    }

    /// <summary>
    ///     A single-page TIFF must report exactly one level and hand back the
    ///     original bytes rather than a rewritten copy.
    /// </summary>
    [CorpusFact]
    public void SinglePageTiff_ReportsOneLevelAndIsReturnedUnchanged()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, PgWiiBuild);
        Assert.SkipWhen(!Directory.Exists(root), "PG Wii build not present");

        var single = Directory.EnumerateFiles(root, "*.tif", SearchOption.AllDirectories)
            .Select(File.ReadAllBytes)
            .FirstOrDefault(data => TiffMipChain.GetLevelCount(data) == 1);
        Assert.SkipWhen(single == null, "No single-page TIFF present");

        Assert.Same(single, TiffMipChain.ExtractLevel(single, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TiffMipChain.ExtractLevel(single, 1));
    }

    /// <summary>
    ///     Whole-build sweep: every stored level of every shipped TIFF decodes,
    ///     and every multipage chain is an exact floor-halved mip chain — which
    ///     is what justifies exporting the extra pages as <c>_mipN.png</c>
    ///     rather than as unrelated pages.
    /// </summary>
    [CorpusFact]
    public void PgWiiTiffCorpus_EveryLevelDecodesAndEveryChainIsAnExactMipChain()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, PgWiiBuild);
        Assert.SkipWhen(!Directory.Exists(root), "PG Wii build not present");

        var files = Directory.EnumerateFiles(root, "*.tif", SearchOption.AllDirectories)
            .OrderBy(static f => f, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(2099, files.Count);

        var withIfds = 0;
        var multiPage = 0;
        var framesDecoded = 0;
        var failures = new List<string>();

        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file);
            var levels = TiffMipChain.GetLevelCount(data);
            if (levels == 0)
            {
                continue; // 96 zero-byte files
            }

            withIfds++;
            if (levels > 1)
            {
                multiPage++;
            }

            var previous = (Width: 0, Height: 0);
            for (var level = 0; level < levels; level++)
            {
                try
                {
                    using var stream = new MemoryStream(TiffMipChain.ExtractLevel(data, level), false);
                    using var image = TiffDecoder.Instance.Decode<Rgba32>(
                        new DecoderOptions { MaxFrames = 1 }, stream);
                    framesDecoded++;

                    if (level > 0)
                    {
                        Assert.Equal(Math.Max(1, previous.Width / 2), image.Width);
                        Assert.Equal(Math.Max(1, previous.Height / 2), image.Height);
                    }

                    previous = (image.Width, image.Height);
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(file)} level {level}: {ex.Message}");
                }
            }
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count} level failures:\n{string.Join("\n", failures.Take(10))}");
        Assert.Equal(2003, withIfds);
        Assert.Equal(1487, multiPage);
        Assert.Equal(7308, framesDecoded);
    }
}
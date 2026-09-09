using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacHalfwordRleTests(TestPaths paths)
{
    [Fact]
    public void Decompress_RepeatCountsHalfwordsWithoutBiasAndLiteralAddsOne()
    {
        Assert.Equal(new byte[] { 1, 2, 1, 2, 1, 2 }, ZodiacHalfwordRle.Decompress(Stream(6, 0x83, 1, 2), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, ZodiacHalfwordRle.Decompress(Stream(4, 1, 1, 2, 3, 4), token: TestContext.Current.CancellationToken));
        Assert.Equal(Enumerable.Repeat(new byte[] { 0xAB, 0xCD }, 127).SelectMany(value => value).ToArray(),
            ZodiacHalfwordRle.Decompress(Stream(254, 0xFF, 0xAB, 0xCD), token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_ZeroRunsConsumeOperandsAndNonzeroAlignmentIsPreservedAsPadding()
    {
        var source = Stream(2, 0x80, 0x12, 0x34, 0, 0x1F, 0x7C);
        source[^1] = 0xEE;
        Assert.Equal(new byte[] { 0x1F, 0x7C }, ZodiacHalfwordRle.Decompress(source, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decompress_RejectsOddSizesTruncationOverrunsAndUnexpectedTail()
    {
        byte[][] invalid =
        [
            [], [0x50, 2], Stream(0, 0), Stream(3, 0x82, 1, 2),
            Stream(2, 0x82, 1, 2), Stream(4, 0x81, 1, 2),
            [.. Stream(2, 0x81, 1, 2), 0, 0, 0, 0]
        ];
        foreach (var source in invalid)
        {
            Assert.Throws<InvalidDataException>(() => ZodiacHalfwordRle.Decompress(source, TestContext.Current.CancellationToken));
        }

        Assert.Throws<OperationCanceledException>(() => ZodiacHalfwordRle.Decompress([], new CancellationToken(true)));
    }

    [Fact]
    public void DecodeImage_UsesProven128SquareAndExactMagentaKeyWithDirectColours()
    {
        var commands = new List<byte> { 1, 0x1F, 0x7C, 0x1F, 0 };
        var remaining = 16382;
        while (remaining > 0)
        {
            var count = Math.Min(127, remaining);
            commands.Add((byte)(0x80 | count));
            commands.Add(0xE0);
            commands.Add(0x03);
            remaining -= count;
        }

        var entry = new ZodiacTextureBank.Entry("overlay", 0, [0, 0, 0, 0], 4, Stream(32768, [.. commands]));
        var image = ZodiacTextureBank.DecodeImage(entry, TestContext.Current.CancellationToken);
        Assert.Equal(128, image.Width);
        Assert.Equal(128, image.Height);
        Assert.Equal(new byte[] { 255, 0, 255, 0, 255, 0, 0, 255, 0, 255, 0, 255 }, image.Rgba[..12]);
    }

    [Fact]
    public void Corpus_All23DirectColourOverlaysMatchIndependentDecodedHash()
    {
        var textures = ZodiacTextureBank.Parse(ZodiacCorpus.ReadMember(paths, "textures.lvc"));
        var overlays = textures.Where(entry => entry.IsOverlay).ToArray();
        Assert.Equal(23, overlays.Length);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in overlays)
        {
            var decoded = ZodiacHalfwordRle.Decompress(entry.Art, TestContext.Current.CancellationToken);
            Assert.Equal(32768, decoded.Length);
            digest.AppendData(decoded);
            var image = ZodiacTextureBank.DecodeImage(entry, TestContext.Current.CancellationToken);
            Assert.Equal(128, image.Width);
            Assert.Equal(128, image.Height);
            var transparent = 0;
            for (var pixel = 0; pixel < 16384; pixel++)
            {
                if (image.Rgba[pixel * 4 + 3] == 0)
                {
                    transparent++;
                }
            }

            Assert.InRange(transparent, 15000, 16383);
        }

        Assert.Equal("e6f8ac2135890055b8bf809c1cd2c12055f07feed0c68f02a17373d2469cd92a",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
        Assert.All(textures, entry => Assert.True(entry.IsGbaPage || entry.IsOverlay));
    }

    private static byte[] Stream(int size, params byte[] commands)
    {
        var bytes = new byte[(4 + commands.Length + 3) & ~3];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, ((uint)size << 8) | 0x50u);
        commands.CopyTo(bytes, 4);
        return bytes;
    }
}
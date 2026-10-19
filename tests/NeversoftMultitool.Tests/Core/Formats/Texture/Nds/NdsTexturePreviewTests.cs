using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Nds;

/// <summary>Checks preview selection, cached companion validation and cancellation without game files or primary rereads.</summary>
public sealed class NdsTexturePreviewTests
{
    private const uint FirstPixelId = 0x00025398;
    private const uint SecondPixelId = 0x0021fcbb;

    /// <summary>Counting rejects cancellation during actual companion validation and never visits a later blob.</summary>
    /// <param name="readIndex">Whether the first or second of three validation reads cancels the count.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TextureCountForwardsCancellationDuringCompanionValidation(int readIndex)
    {
        const uint unreadPixelId = 0x00abcdef;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (SecondPixelId, NdsTextureFormat.Direct16),
            (unreadPixelId, NdsTextureFormat.Direct16));
        var original = data.ToArray();
        var source = new CountingSource
        {
            Primary = data,
            Companions =
            {
                [NdsTextureCompanions.TexelName(FirstPixelId)] = CreatePixels(0x801f),
                [NdsTextureCompanions.TexelName(SecondPixelId)] = CreatePixels(0x83e0),
                [NdsTextureCompanions.TexelName(unreadPixelId)] = CreatePixels(0xfc00)
            }
        };
        source.AfterRead = _ =>
        {
            if (source.CompanionReads.Count == readIndex + 1)
            {
                cancellation.Cancel();
            }
        };

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => TextureSourceDecoding.CountTextures(
            source, TextureFileFormat.NdsTextureBank, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(readIndex + 1, source.CompanionReads.Count);
        Assert.DoesNotContain(NdsTextureCompanions.TexelName(unreadPixelId), source.CompanionReads);
        Assert.Equal(1, source.PrimaryReads);
        Assert.Equal(original, data);
        Assert.Same(data, source.Primary);
    }

    /// <summary>The ordinary counting route validates all records using cached original companions and leaves source bytes intact.</summary>
    [Fact]
    public void TextureCountRetainsValidBankCountAndCachedCompanionReads()
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (FirstPixelId, NdsTextureFormat.Direct16));
        var original = data.ToArray();
        var pixels = CreatePixels(0x801f);
        var originalPixels = pixels.ToArray();
        var source = new CountingSource
        {
            Primary = data,
            Companions = { [NdsTextureCompanions.TexelName(FirstPixelId)] = pixels }
        };

        var count = TextureSourceDecoding.CountTextures(source, TextureFileFormat.NdsTextureBank,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        Assert.Equal(NdsTextureCompanions.TexelName(FirstPixelId), Assert.Single(source.CompanionReads));
        Assert.Equal(1, source.PrimaryReads);
        Assert.Equal(original, data);
        Assert.Equal(originalPixels, pixels);
        Assert.Same(data, source.ReadBytes());
    }

    /// <summary>The selected record keeps its original metadata and bottom-up pixels while each companion is read once.</summary>
    [Fact]
    public void SelectedRecordUsesValidatedCachedPixelsAndAlreadyReadBank()
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (SecondPixelId, NdsTextureFormat.Direct16));
        var originalBank = data.ToArray();
        var selectedPixels = CreatePixels(0x83e0);
        BinaryPrimitives.WriteUInt16LittleEndian(selectedPixels, 0xfc00);
        BinaryPrimitives.WriteUInt16LittleEndian(selectedPixels.AsSpan(126), 0x03e0);
        var originalPixels = selectedPixels.ToArray();
        var source = new CountingSource
        {
            Primary = [0xff],
            Companions =
            {
                [NdsTextureCompanions.TexelName(FirstPixelId)] = CreatePixels(0x801f),
                [NdsTextureCompanions.TexelName(SecondPixelId)] = selectedPixels
            }
        };

        var preview = Assert.IsType<(byte[] Rgba, NdsTextureEntry Entry)>(
            NdsTextureCompanions.ReadPreview(source, data, 1, TestContext.Current.CancellationToken));

        Assert.Equal(SecondPixelId, preview.Entry.PixelId);
        Assert.Equal(128, preview.Entry.PixelBytes);
        Assert.Equal((uint)NdsTextureFormat.Direct16 << 26, preview.Entry.TexImageParam);
        Assert.Equal(NdsTextureFormat.Direct16, preview.Entry.Format);
        Assert.Equal(8, preview.Entry.Width);
        Assert.Equal(8, preview.Entry.Height);
        Assert.False(preview.Entry.Color0Transparent);
        Assert.Empty(preview.Entry.Palette);
        var expected = new byte[8 * 8 * 4];
        for (var offset = 0; offset < expected.Length; offset += 4)
        {
            expected[offset + 1] = 255;
            expected[offset + 3] = 255;
        }

        expected[7 * 8 * 4 + 1] = 0;
        expected[7 * 8 * 4 + 2] = 255;
        expected[7 * 4 + 3] = 0;
        Assert.Equal(expected, preview.Rgba);
        Assert.Equal(new[] { NdsTextureCompanions.TexelName(FirstPixelId), NdsTextureCompanions.TexelName(SecondPixelId) },
            source.CompanionReads);
        Assert.Equal(0, source.PrimaryReads);
        Assert.Equal(originalBank, data);
        Assert.Equal(originalPixels, selectedPixels);
        Assert.Same(source.Primary, source.ReadBytes());
    }

    /// <summary>Repeated records retain their positions while the shared length/decode cache reads their single blob once.</summary>
    [Fact]
    public void DuplicatePixelIdentifiersDoNotReadTheCompanionAgain()
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (FirstPixelId, NdsTextureFormat.Direct16));
        var source = CreateSource();

        var preview = Assert.IsType<(byte[] Rgba, NdsTextureEntry Entry)>(
            NdsTextureCompanions.ReadPreview(source, data, 1, TestContext.Current.CancellationToken));

        Assert.Equal(FirstPixelId, preview.Entry.PixelId);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, preview.Rgba.AsSpan(0, 4).ToArray());
        Assert.Equal(NdsTextureCompanions.TexelName(FirstPixelId), Assert.Single(source.CompanionReads));
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>Invalid selections remain absent after the original entire-bank validation has completed.</summary>
    /// <param name="textureIndex">A negative, first out-of-range, or very large record index.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void InvalidSelectionReturnsNullAfterBankValidation(int textureIndex)
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (SecondPixelId, NdsTextureFormat.Direct16));
        var source = CreateSource();

        Assert.Null(NdsTextureCompanions.ReadPreview(source, data, textureIndex, TestContext.Current.CancellationToken));

        Assert.Equal(2, source.CompanionReads.Count);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>The original shape, format and size checks reject malformed banks before any companion read.</summary>
    /// <param name="invalidKind">Selects a short bank, unsupported format, or incorrect declared texel length.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InvalidBankReturnsNullWithoutReadingCompanions(int invalidKind)
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16));
        if (invalidKind == 0)
        {
            data = data[..35];
        }
        else if (invalidKind == 1)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 127);
        }

        var source = CreateSource();

        Assert.Null(NdsTextureCompanions.ReadPreview(source, data, 0, TestContext.Current.CancellationToken));

        Assert.Empty(source.CompanionReads);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>A missing or wrong-length unselected companion still rejects the entire bank before decoding.</summary>
    /// <param name="length">The second companion length, with a negative value indicating an absent file.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(127)]
    [InlineData(129)]
    public void MissingOrWrongLengthCompanionRejectsBank(int length)
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (SecondPixelId, NdsTextureFormat.Direct16));
        var source = CreateSource();
        source.Companions[NdsTextureCompanions.TexelName(SecondPixelId)] = length < 0 ? null : new byte[length];

        Assert.Null(NdsTextureCompanions.ReadPreview(source, data, 0, TestContext.Current.CancellationToken));

        Assert.Equal(2, source.CompanionReads.Count);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>Recoverable companion failures keep the existing missing-bank result rather than escaping from preview.</summary>
    /// <param name="failureKind">Selects each exception already recovered by the companion reader.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RecoverableCompanionFailuresReturnNull(int failureKind)
    {
        Exception failure = failureKind switch
        {
            0 => new InvalidDataException("malformed companion"),
            1 => new IOException("unreadable companion"),
            2 => new EndOfStreamException("truncated companion"),
            _ => new NotSupportedException("unsupported companion")
        };
        var source = CreateSource();
        source.AfterRead = _ => throw failure;

        Assert.Null(NdsTextureCompanions.ReadPreview(source,
            CreateBank((FirstPixelId, NdsTextureFormat.Direct16)), 0, TestContext.Current.CancellationToken));

        Assert.Single(source.CompanionReads);
    }

    /// <summary>A validated 4x4 record retains the decoder's explicit missing-block exception.</summary>
    [Fact]
    public void UnsupportedCompressedRecordPreservesDecoderFailure()
    {
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Compressed4X4));
        var source = CreateSource();
        source.Companions[NdsTextureCompanions.TexelName(FirstPixelId)] = new byte[16];

        var error = Assert.Throws<InvalidDataException>(() =>
            NdsTextureCompanions.ReadPreview(source, data, 0, TestContext.Current.CancellationToken));

        Assert.Equal("DS 4x4-compressed textures need a second palette-index block the bank does not carry.", error.Message);
        Assert.Single(source.CompanionReads);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>A pre-canceled preview never accesses primary or companion bytes and retains the supplied token.</summary>
    [Fact]
    public void PreCancellationStopsBeforeSourceAccess()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var source = CreateSource();

        var error = Assert.Throws<OperationCanceledException>(() => NdsTextureCompanions.ReadPreview(source,
            CreateBank((FirstPixelId, NdsTextureFormat.Direct16)), 0, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(source.CompanionReads);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>Cancellation within a synchronous read rejects its result and prevents later companion reads or decoding.</summary>
    /// <param name="readIndex">Cancels during the first or final validation read.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ReadTimeCancellationStopsValidationAndPublication(int readIndex)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var source = CreateSource();
        source.AfterRead = _ =>
        {
            if (source.CompanionReads.Count == readIndex + 1)
            {
                cancellation.Cancel();
            }
        };
        var data = CreateBank((FirstPixelId, NdsTextureFormat.Direct16), (SecondPixelId, NdsTextureFormat.Direct16));

        var error = Assert.Throws<OperationCanceledException>(() =>
            NdsTextureCompanions.ReadPreview(source, data, 0, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(readIndex + 1, source.CompanionReads.Count);
        Assert.Equal(0, source.PrimaryReads);
    }

    /// <summary>Cancellation originating in the source remains the original exception and is never treated as a missing blob.</summary>
    [Fact]
    public void SourceCancellationPreservesOriginalFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new OperationCanceledException(cancellation.Token);
        var source = CreateSource();
        source.AfterRead = _ => throw failure;

        var observed = Record.Exception(() => NdsTextureCompanions.ReadPreview(source,
            CreateBank((FirstPixelId, NdsTextureFormat.Direct16)), 0, TestContext.Current.CancellationToken));

        Assert.Same(failure, observed);
        Assert.Single(source.CompanionReads);
    }

    /// <summary>Creates the smallest serialized bank using the established header and 28-byte record layout.</summary>
    /// <param name="records">The bounded records whose texel blobs are supplied by the counting source.</param>
    /// <returns>An eight-by-eight bank without palette records, suitable for direct color and 4x4 rejection.</returns>
    private static byte[] CreateBank(params (uint Id, NdsTextureFormat Format)[] records)
    {
        var data = new byte[8 + records.Length * 28];
        BinaryPrimitives.WriteUInt16LittleEndian(data, checked((ushort)records.Length));
        for (var index = 0; index < records.Length; index++)
        {
            var (id, format) = records[index];
            var offset = 8 + index * 28;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 4), (uint)(8 * 8 * NdsTextureBank.BitsPerTexel(format) / 8));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 8), (uint)format << 26);
        }

        return data;
    }

    /// <summary>Encodes a bounded eight-by-eight direct-color companion.</summary>
    /// <param name="value">The BGR555 color and bit-15 alpha value repeated for every texel.</param>
    /// <returns>The 128-byte original companion payload.</returns>
    private static byte[] CreatePixels(ushort value)
    {
        var pixels = new byte[128];
        for (var offset = 0; offset < pixels.Length; offset += 2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset), value);
        }

        return pixels;
    }

    /// <summary>Creates two known companion blobs without opening a stream or materializing a primary bank.</summary>
    /// <returns>A borrowed in-memory source retained by its test.</returns>
    private static CountingSource CreateSource()
    {
        return new CountingSource
        {
            Companions =
            {
                [NdsTextureCompanions.TexelName(FirstPixelId)] = CreatePixels(0x801f),
                [NdsTextureCompanions.TexelName(SecondPixelId)] = CreatePixels(0x83e0)
            }
        };
    }

    /// <summary>Observes exact borrowed companion reads and detects any unexpected primary read or fallback lookup.</summary>
    private sealed class CountingSource : AssetSource
    {
        /// <summary>The original primary payload, deliberately independent of the bank supplied to preview.</summary>
        internal byte[] Primary { get; init; } = [0xff];

        /// <summary>The original companion payloads, including explicit missing results.</summary>
        internal Dictionary<string, byte[]?> Companions { get; } = new(StringComparer.Ordinal);

        /// <summary>The exact companion read order, including failed reads.</summary>
        internal List<string> CompanionReads { get; } = [];

        /// <summary>A synchronous read observer used to inject cancellation or the original source failure.</summary>
        internal Action<string>? AfterRead { get; set; }

        /// <summary>Counts primary reads so preview cannot silently reparse another payload.</summary>
        internal int PrimaryReads { get; private set; }

        /// <summary>The stable source label, independent of the supplied bank bytes.</summary>
        public override string DisplayName => "memory::bank.textureinfo.bin";

        /// <summary>The primary asset's original basename.</summary>
        public override string EntryName => "bank.textureinfo.bin";

        /// <summary>Returns the retained primary payload and records unexpected reopening.</summary>
        /// <returns>The source's original byte array.</returns>
        public override byte[] ReadBytes()
        {
            PrimaryReads++;
            return Primary;
        }

        /// <summary>Checks the exact companion dictionary without reading or substituting another name.</summary>
        /// <param name="nameWithExtension">The complete companion basename.</param>
        /// <returns>Whether a nonmissing original payload exists.</returns>
        public override bool CompanionExists(string nameWithExtension)
        {
            return Companions.TryGetValue(nameWithExtension, out var bytes) && bytes is not null;
        }

        /// <summary>Records an exact-name read, invokes its observer and returns the original retained bytes.</summary>
        /// <param name="nameWithExtension">The complete companion basename.</param>
        /// <returns>The original byte array, or null for a missing companion.</returns>
        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            CompanionReads.Add(nameWithExtension);
            AfterRead?.Invoke(nameWithExtension);
            return Companions.GetValueOrDefault(nameWithExtension);
        }

        /// <summary>Rejects stem-based fallback because DS records identify one exact companion name.</summary>
        /// <param name="stem">The unused companion stem.</param>
        /// <param name="extensions">The unused fallback extensions.</param>
        /// <param name="subdirs">The unused fallback directories.</param>
        /// <returns>This source does not support fallback lookups.</returns>
        /// <exception cref="InvalidOperationException">A preview attempted a different companion resolution path.</exception>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null)
        {
            throw new InvalidOperationException("DS preview must resolve the original exact companion name.");
        }
    }
}

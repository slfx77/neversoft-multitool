using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SfxVabMetadataPrefixTests
{
    private const int MaximumPrefixLength = 0x10820;
    private const int ToneStart = 0x820;
    private static readonly SfxBankSample[] Samples =
    [
        new(1, 16, 11025, 1, "SPU-ADPCM"),
        new(2, 16, 11025, 1, "SPU-ADPCM")
    ];

    /// <summary>The last addressable tone fits, short reads accumulate, and the next byte is never requested.</summary>
    [Fact]
    public void PrefixReadStopsAtMaximumToneExtentWithoutProbingTheTail()
    {
        var expected = CreatePattern(MaximumPrefixLength);
        using var stream = new PrefixReadStream(expected, 13,
            new InvalidOperationException("The waveform tail must not be read."));

        var actual = SfxCueResolver.ReadVabCueMetadataPrefix(stream);

        Assert.Equal(expected, actual);
        Assert.Equal(MaximumPrefixLength, stream.BytesRead);
        Assert.Equal(0, stream.EndReads);
        Assert.True(stream.ReadCalls > 1);
        Assert.InRange(stream.LargestRequest, 1, MaximumPrefixLength);
        Assert.False(stream.Closed);
    }

    /// <summary>EOF retains the true length, including partial tone records, rather than a zero-filled tail.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(0x81F)]
    [InlineData(0x820)]
    [InlineData(0x839)]
    public void PrefixReadPreservesActualShortLength(int length)
    {
        var expected = CreatePattern(length);
        using var stream = new PrefixReadStream(expected, 7);

        var actual = SfxCueResolver.ReadVabCueMetadataPrefix(stream);

        Assert.Equal(length, actual.Length);
        Assert.Equal(expected, actual);
        Assert.Equal(length, stream.BytesRead);
        Assert.Equal(1, stream.EndReads);
        Assert.False(stream.Closed);
    }

    /// <summary>The borrowed-stream seam preserves original failures for the existing filesystem catch policy.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrefixReadPropagatesOriginalReadFailure(bool unauthorized)
    {
        Exception expected = unauthorized
            ? new UnauthorizedAccessException("Synthetic denied prefix")
            : new IOException("Synthetic unreadable prefix");
        using var stream = new PrefixReadStream([], 7, expected);

        var actual = Assert.ThrowsAny<Exception>(() => SfxCueResolver.ReadVabCueMetadataPrefix(stream));

        Assert.Same(expected, actual);
        Assert.False(stream.Closed);
    }

    /// <summary>Raw slot 127 and category 15 remain addressable even when program tone counts are zero.</summary>
    [Theory]
    [InlineData(127)]
    [InlineData(255)]
    public void HighestToneUsesMaskedRawProgramWithoutProgramToneCountGating(int program)
    {
        var metadata = CreateMetadata(MaximumPrefixLength, 128);
        WriteTone(metadata, 127, 15, 2);
        var cues = SfxTestBuilder.CreateSfx([program], [15]);

        var mappings = ReadPathAndCheckByteParity(metadata, cues);

        var mapping = Assert.Single(mappings);
        Assert.NotNull(mapping.Cue);
        Assert.Equal(program, mapping.Cue.Program);
        Assert.Equal(15, mapping.Cue.Category);
        Assert.Equal(0, mapping.CueIndex);
        Assert.Equal(2, mapping.BankSample.ExternalIndex);
        Assert.Equal(44100, mapping.EffectiveSampleRate);
    }

    /// <summary>Having the VAG and pitch fields does not make an incomplete 32-byte tone acceptable.</summary>
    [Theory]
    [InlineData(24)]
    [InlineData(31)]
    public void IncompleteToneKeepsFullBankFallback(int toneBytes)
    {
        var metadata = CreateMetadata(ToneStart + toneBytes);
        WriteTone(metadata, 0, 0, 2);

        var mappings = ReadPathAndCheckByteParity(metadata, SfxTestBuilder.CreateSfx([0]));

        Assert.Equal(2, mappings.Count);
        Assert.Null(mappings[0].Cue);
        Assert.Null(mappings[1].Cue);
        Assert.Equal(1, mappings[0].BankSample.ExternalIndex);
        Assert.Equal(2, mappings[1].BankSample.ExternalIndex);
    }

    /// <summary>An incomplete later tone is skipped without replacing an earlier resolved cue by a bank fallback.</summary>
    [Fact]
    public void EarlierCompleteToneSurvivesLaterTruncatedTone()
    {
        var metadata = CreateMetadata(ToneStart + 32 + 31);
        WriteTone(metadata, 0, 0, 1);
        WriteTone(metadata, 0, 1, 2);

        var mappings = ReadPathAndCheckByteParity(metadata, SfxTestBuilder.CreateSfx([0, 0], [0, 1]));

        var mapping = Assert.Single(mappings);
        Assert.NotNull(mapping.Cue);
        Assert.Equal(0, mapping.CueIndex);
        Assert.Equal(1, mapping.BankSample.ExternalIndex);
    }

    /// <summary>Real tiny companion files and explicit bytes keep the same cue identity and tuned, clamped rate.</summary>
    [Theory]
    [InlineData(60, 60, 0, 44100)]
    [InlineData(72, 60, 0, 88200)]
    [InlineData(60, 60, 64, 42845)]
    [InlineData(0, 127, 255, 2000)]
    [InlineData(127, 0, 0, 96000)]
    public void PublicPathAndByteResolutionPreserveCueRateAndIdentity(int note, int center, int shift, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var sfx = SfxTestBuilder.CreateSfx([0], [1], loops: [true], note: (byte)note);
        var bank = SfxTestBuilder.CreateVab([16, 16]);
        WriteTone(bank, 0, 1, 2, (byte)center, (byte)shift);
        var sfxPath = Path.Combine(directory.Path, "rate.sfx");
        File.WriteAllBytes(sfxPath, sfx);
        File.WriteAllBytes(Path.ChangeExtension(sfxPath, ".vab"), bank);

        var success = SfxExtractor.TryResolveSamples(sfx, new SfxExtractor.SfxBankBytes(bank, "VAB"),
            out var resolution, out var error);
        var fromPath = SfxExtractor.EnumerateSamples(sfxPath);

        Assert.True(success, error);
        var resolved = Assert.IsType<SfxResolution>(resolution);
        Assert.Equal(SfxResolutionKind.ResolvedCues, resolved.Kind);
        Assert.Equal(resolved.Samples, fromPath);
        var sample = Assert.Single(fromPath);
        Assert.Equal(0, sample.CueIndex);
        Assert.Equal(2, sample.BankSampleIndex);
        Assert.Equal(expectedRate, sample.SampleRate);
        Assert.Equal(0xB0, sample.Alias);
        Assert.True(sample.Loop);
        Assert.True(SfxExtractor.CanExtract(sfxPath, out var pathError), pathError);
    }

    /// <summary>Invalid categories, programs and signed VAG references preserve the established public fallback.</summary>
    [Theory]
    [InlineData("category")]
    [InlineData("program")]
    [InlineData("zero-vag")]
    [InlineData("negative-vag")]
    [InlineData("past-vag-count")]
    [InlineData("missing-sample")]
    public void NoValidCuePreservesPublicFullBankFallback(string invalid)
    {
        using var directory = new AudioConversionTestDirectory();
        var bank = invalid == "missing-sample"
            ? SfxTestBuilder.CreateVab([16, 0]) : SfxTestBuilder.CreateVab([16, 16]);
        var program = invalid == "program" ? 1 : 0;
        var category = invalid == "category" ? 16 : 1;
        var sfx = SfxTestBuilder.CreateSfx([program], [category]);
        short vag = invalid switch
        {
            "zero-vag" => 0,
            "negative-vag" => -1,
            "past-vag-count" => 3,
            _ => 2
        };
        WriteTone(bank, 0, 1, vag);
        var sfxPath = Path.Combine(directory.Path, "fallback.sfx");
        File.WriteAllBytes(sfxPath, sfx);
        File.WriteAllBytes(Path.ChangeExtension(sfxPath, ".vab"), bank);

        var success = SfxExtractor.TryResolveSamples(sfx, new SfxExtractor.SfxBankBytes(bank, "VAB"),
            out var resolution, out var error);
        var fromPath = SfxExtractor.EnumerateSamples(sfxPath);

        Assert.True(success, error);
        var resolved = Assert.IsType<SfxResolution>(resolution);
        Assert.Equal(SfxResolutionKind.FullBankFallback, resolved.Kind);
        Assert.Equal(resolved.Samples, fromPath);
        Assert.Equal(invalid == "missing-sample" ? 1 : 2, fromPath.Count);
        for (var index = 0; index < fromPath.Count; index++)
        {
            Assert.Equal(index + 1, fromPath[index].CueIndex);
            Assert.Equal(index + 1, fromPath[index].BankSampleIndex);
            Assert.Equal(-1, fromPath[index].Alias);
        }
    }

    /// <summary>Explicit bank bytes retain precedence even over a physical path that would throw if opened.</summary>
    [Fact]
    public void BankDataTakesPrecedenceOverInvalidPhysicalPath()
    {
        var metadata = CreateMetadata(ToneStart + 32);
        WriteTone(metadata, 0, 0, 2);
        Assert.True(SfxCueResolver.TryParseCues(SfxTestBuilder.CreateSfx([0]), out var cues, out var error), error);

        var mappings = SfxCueResolver.CreateCueMappings(cues, new SfxBankSource("\0", "VAB", Samples, metadata));

        var mapping = Assert.Single(mappings);
        Assert.NotNull(mapping.Cue);
        Assert.Equal(2, mapping.BankSample.ExternalIndex);
    }

    private static List<SfxCueMapping> ReadPathAndCheckByteParity(byte[] metadata, byte[] sfx)
    {
        using var directory = new AudioConversionTestDirectory();
        var bankPath = Path.Combine(directory.Path, "metadata.vab");
        File.WriteAllBytes(bankPath, metadata);
        Assert.True(SfxCueResolver.TryParseCues(sfx, out var cues, out var error), error);

        var fromBytes = SfxCueResolver.CreateCueMappings(cues, new SfxBankSource("", "VAB", Samples, metadata));
        var fromPath = SfxCueResolver.CreateCueMappings(cues, new SfxBankSource(bankPath, "VAB", Samples));

        Assert.Equal(fromBytes, fromPath);
        return fromPath;
    }

    private static byte[] CreatePattern(int length)
    {
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)(index % 251);
        }

        return bytes;
    }

    private static byte[] CreateMetadata(int length, ushort programCount = 1)
    {
        var bytes = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x56414270);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x12), programCount);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x16), 2);
        return bytes;
    }

    private static void WriteTone(byte[] bytes, int program, int category, short vag, byte center = 60, byte shift = 0)
    {
        var offset = ToneStart + program * 0x200 + category * 32;
        bytes[offset + 4] = center;
        bytes[offset + 5] = shift;
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 22), vag);
    }

    /// <summary>A forward-only cursor whose optional tail failure makes a read beyond the cap observable.</summary>
    private sealed class PrefixReadStream(byte[] bytes, int maximumRead, Exception? endFailure = null) : Stream
    {
        public int BytesRead { get; private set; }
        public int ReadCalls { get; private set; }
        public int EndReads { get; private set; }
        public int LargestRequest { get; private set; }
        public bool Closed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            LargestRequest = Math.Max(LargestRequest, count);
            if (BytesRead == bytes.Length)
            {
                EndReads++;
                if (endFailure != null)
                {
                    throw endFailure;
                }

                return 0;
            }

            var read = Math.Min(count, Math.Min(maximumRead, bytes.Length - BytesRead));
            bytes.AsSpan(BytesRead, read).CopyTo(buffer.AsSpan(offset, read));
            BytesRead += read;
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

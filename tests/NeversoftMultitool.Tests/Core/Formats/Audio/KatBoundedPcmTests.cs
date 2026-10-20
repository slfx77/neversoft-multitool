using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises real bounded KAT export against retained byte decoders and independently authored edge cases.</summary>
public sealed class KatBoundedPcmTests
{
    private static readonly short[] OrderingSamples = [15, 62, 47, 0];
    private static readonly short[] ClampSamples =
        [238, 808, 2174, 5451, 13311, 32162, 32767, 32767, 0, -32767, -32768, -32768];
    private static readonly string[] SparseNames = ["001.wav", "003.wav"];

    /// <summary>All formats preserve bytes across read/output windows and deliberately short original reads.</summary>
    [Theory]
    [InlineData(4u, false)]
    [InlineData(4u, true)]
    [InlineData(8u, false)]
    [InlineData(8u, true)]
    [InlineData(16u, false)]
    [InlineData(16u, true)]
    [InlineData(0u, false)]
    [InlineData(0u, true)]
    public void AllFormatsMatchRetainedDecodersAcrossWindows(uint bits, bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var encoded = Pattern(64 * 1024 + 3);
        var bank = Bank([encoded], [bits]);
        var start = bank.Length - encoded.Length;
        using var cursor = new GuardedKatStream(bank, bank.Length, start, 31);
        var destination = Path.Combine(output.Path, "actual");

        var actual = Extract(cursor, batch, destination, expectedFiles: 1, TestContext.Current.CancellationToken);

        Assert.NotNull(actual);
        Assert.Equal(batch ? Path.Combine(destination, "bank", "000.wav") : Path.Combine(destination, "bank_000.wav"), actual);
        Assert.Equal(File.ReadAllBytes(Expected(OriginalDecode(encoded, bits), output.Path)), File.ReadAllBytes(actual));
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.True(cursor.PayloadBytesRead > encoded.Length);
        Assert.True(cursor.CanRead);
    }

    /// <summary>Known nibble vectors independently pin low-first order, initial state and both clamps.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AicaOrderingAndClampsMatchGoldenSamples(bool clamps)
    {
        using var output = new AudioConversionTestDirectory();
        byte[] encoded = clamps ? [0x77, 0x77, 0x77, 0x77, 0xFF, 0xFF] : [0x10, 0x98];
        var samples = clamps ? ClampSamples : OrderingSamples;

        var actual = KatExtractor.ExtractSingleToWav(Bank([encoded], [4]), "bank", 0, output.Path);

        Assert.NotNull(actual);
        Assert.Equal(samples, KatExtractor.DecodeAicaAdpcm(encoded, TestContext.Current.CancellationToken));
        Assert.Equal(File.ReadAllBytes(Expected(samples, output.Path)), File.ReadAllBytes(actual));
    }

    /// <summary>Actual EOF after admission limits every supported decoder to the observed short prefix.</summary>
    [Theory]
    [InlineData(4u, 0)]
    [InlineData(4u, 3)]
    [InlineData(8u, 7)]
    [InlineData(16u, 1)]
    [InlineData(16u, 3)]
    [InlineData(0u, 5)]
    public void ActualShortPrefixRetainsOldReadBytesSemantics(uint bits, int actualBytes)
    {
        using var output = new AudioConversionTestDirectory();
        var encoded = Pattern(64);
        var complete = Bank([encoded], [bits]);
        var start = complete.Length - encoded.Length;
        var truncated = complete[..(start + actualBytes)];
        var samples = OriginalDecode(encoded[..actualBytes], bits);
        foreach (var batch in new[] { false, true })
        {
            using var cursor = new GuardedKatStream(truncated, complete.Length, start, 3);
            var destination = Path.Combine(output.Path, batch ? "batch" : "single");

            var actual = Extract(cursor, batch, destination, samples.Length == 0 ? 0 : 1, TestContext.Current.CancellationToken);

            Assert.Equal(1, cursor.EofReads);
            Assert.True(cursor.CanRead);
            if (samples.Length == 0)
            {
                Assert.Null(actual);
                Assert.False(Directory.Exists(destination));
                continue;
            }
            Assert.NotNull(actual);
            Assert.Equal(File.ReadAllBytes(Expected(samples, output.Path)), File.ReadAllBytes(actual));
        }
    }

    /// <summary>Zero scans include discarded PCM16 tail bytes and precede unsupported or empty-decode skips.</summary>
    [Theory]
    [InlineData("odd-nonzero-tail")]
    [InlineData("odd-only")]
    [InlineData("zero-aica")]
    [InlineData("zero-pcm8")]
    [InlineData("unsupported")]
    public void OriginalSkipRulesAndOddTailRemain(string kind)
    {
        using var output = new AudioConversionTestDirectory();
        byte[] encoded = kind switch
        {
            "odd-nonzero-tail" => [0, 0, 1],
            "odd-only" => [1],
            "unsupported" => [1, 2],
            _ => new byte[17]
        };
        uint bits = kind switch { "zero-aica" => 4, "zero-pcm8" => 8, "unsupported" => 12, _ => 16 };
        var bank = Bank([encoded], [bits]);
        using var cursor = new GuardedKatStream(bank, bank.Length, bank.Length - encoded.Length);

        var actual = Extract(cursor, true, output.Path, kind == "odd-nonzero-tail" ? 1 : 0, TestContext.Current.CancellationToken);

        Assert.Equal(encoded.Length + (kind == "odd-nonzero-tail" ? 2 : 0), cursor.PayloadBytesRead);
        if (kind == "odd-nonzero-tail")
        {
            Assert.NotNull(actual);
            Assert.Equal(File.ReadAllBytes(Expected([0], output.Path)), File.ReadAllBytes(actual));
        }
        else
        {
            Assert.Null(actual);
            Assert.False(Directory.Exists(Path.Combine(output.Path, "bank")));
        }
    }

    /// <summary>Full read failure wins over all-zero and unsupported skip decisions before any output.</summary>
    [Theory]
    [InlineData(4u, true, false)]
    [InlineData(4u, true, true)]
    [InlineData(12u, false, false)]
    [InlineData(12u, false, true)]
    [InlineData(16u, false, false)]
    [InlineData(16u, false, true)]
    public void LateOriginalReadFailurePrecedesSkipAndOutput(uint bits, bool zeros, bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var encoded = zeros ? new byte[64 * 1024 + 3] : Pattern(64 * 1024 + 3);
        var bank = Bank([encoded], [bits]);
        var start = bank.Length - encoded.Length;
        var original = new IOException("Original selected KAT tail failed.");
        using var cursor = new GuardedKatStream(bank, bank.Length, start, 251)
        {
            FailureOffset = start + 64 * 1024 + 1,
            Failure = original
        };
        var destination = Path.Combine(output.Path, "unopened");

        if (batch)
        {
            var result = KatExtractor.ExtractPreparedToWav(cursor, "bank", destination, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal(original.Message, result.ErrorMessage);
        }
        else
        {
            var failure = Assert.Throws<IOException>(() => KatExtractor.ExtractSingleFromStream(cursor, "bank", 0,
                destination, TestContext.Current.CancellationToken));
            Assert.Same(original, failure);
        }
        Assert.True(cursor.ReadFailureRaised);
        Assert.True(cursor.PayloadBytesRead > 64 * 1024);
        Assert.False(Directory.Exists(destination));
        Assert.True(cursor.CanRead);
    }

    /// <summary>The old unsigned-size cast is still rejected without reading a virtual multi-gigabyte payload.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegativeCastSizeStillRejectsBeforePayloadReads(bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = Bank([[1]], [16]);
        const uint size = 0x80000000;
        BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(12), size);
        using var cursor = new GuardedKatStream(bank, 48L + size, 48);
        var destination = Path.Combine(output.Path, "unopened");

        if (batch)
        {
            var result = KatExtractor.ExtractPreparedToWav(cursor, "bank", destination, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Contains("count", result.ErrorMessage, StringComparison.Ordinal);
        }
        else
        {
            var failure = Assert.Throws<ArgumentOutOfRangeException>(() =>
                KatExtractor.ExtractSingleFromStream(cursor, "bank", 0, destination, TestContext.Current.CancellationToken));
            Assert.Equal("count", failure.ParamName);
        }
        Assert.Equal(0, cursor.PayloadBytesRead);
        Assert.False(Directory.Exists(destination));
    }

    /// <summary>Signed rate validation follows all original skip decisions and cannot truncate a destination.</summary>
    [Theory]
    [InlineData("nonempty")]
    [InlineData("zeros")]
    [InlineData("unsupported")]
    [InlineData("odd-only")]
    public void InvalidRateIsCheckedOnlyForNonemptySupportedSamples(string kind)
    {
        using var output = new AudioConversionTestDirectory();
        byte[] encoded = kind switch { "zeros" => [0, 0], "odd-only" => [1], _ => [1, 2] };
        var bank = Bank([encoded], [kind == "unsupported" ? 12u : 16u], [0x80000000]);
        var target = Path.Combine(output.Path, "bank_000.wav");
        byte[] sentinel = [7, 8, 9];
        File.WriteAllBytes(target, sentinel);
        using var cursor = new GuardedKatStream(bank, bank.Length, bank.Length - encoded.Length);

        if (kind == "nonempty")
        {
            var failure = Assert.Throws<ArgumentOutOfRangeException>(() =>
                KatExtractor.ExtractSingleFromStream(cursor, "bank", 0, output.Path, TestContext.Current.CancellationToken));
            Assert.Equal("sampleRate", failure.ParamName);
        }
        else
        {
            Assert.Null(KatExtractor.ExtractSingleFromStream(cursor, "bank", 0, output.Path, TestContext.Current.CancellationToken));
        }
        Assert.Equal(encoded.Length, cursor.PayloadBytesRead);
        Assert.Equal(sentinel, File.ReadAllBytes(target));
    }

    /// <summary>Observation cancellation retains the exact job token and borrowed input without creating output.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringObservationKeepsTokenAndNoOutput(bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var encoded = Pattern(64);
        var bank = Bank([encoded], [4]);
        var start = bank.Length - encoded.Length;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new GuardedKatStream(bank, bank.Length, start)
        {
            AfterRead = position =>
            {
                if (position > start + 16)
                {
                    cancellation.Cancel();
                }
            }
        };
        var destination = Path.Combine(output.Path, "unopened");

        var failure = Assert.Throws<OperationCanceledException>(() =>
            Extract(cursor, batch, destination, 1, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(Directory.Exists(destination));
        Assert.True(cursor.CanRead);
    }

    /// <summary>Existing batch normalization retains a completed earlier file and reports its original failure/count policy.</summary>
    [Fact]
    public void LaterEntryFailureRetainsEarlierOutputAndErrorCount()
    {
        using var output = new AudioConversionTestDirectory();
        byte[] first = [1, 2];
        var second = Pattern(48);
        var bank = Bank([first, second], [16, 4]);
        var start = bank.Length - first.Length - second.Length;
        var original = new IOException("Original second KAT entry failed.");
        using var cursor = new GuardedKatStream(bank, bank.Length, start)
        {
            FailureOffset = start + first.Length + 32,
            Failure = original
        };

        var result = KatExtractor.ExtractPreparedToWav(cursor, "bank", output.Path, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(original.Message, result.ErrorMessage);
        Assert.Equal(File.ReadAllBytes(Expected(KatExtractor.DecodePcm16(first, TestContext.Current.CancellationToken), output.Path)),
            File.ReadAllBytes(Path.Combine(output.Path, "bank", "000.wav")));
        Assert.False(File.Exists(Path.Combine(output.Path, "bank", "001.wav")));
        Assert.True(cursor.CanRead);
    }

    /// <summary>Complete batch preflight precedes payload/output while single selection keeps its original selected-range policy.</summary>
    [Fact]
    public void LaterBadRangeStillBlocksBatchButNotValidSingleSelection()
    {
        using var output = new AudioConversionTestDirectory();
        var complete = Bank([[1, 2], [3, 4]], [16, 16]);
        var truncated = complete[..^1];
        using var batch = new GuardedKatStream(truncated, truncated.Length, 92);

        var result = KatExtractor.ExtractPreparedToWav(batch, "bank", Path.Combine(output.Path, "batch"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("entry 1", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, batch.PayloadBytesRead);
        Assert.False(Directory.Exists(Path.Combine(output.Path, "batch")));
        using var single = new GuardedKatStream(truncated, truncated.Length, 92);
        Assert.NotNull(KatExtractor.ExtractSingleFromStream(single, "bank", 0, Path.Combine(output.Path, "single"),
            TestContext.Current.CancellationToken));
    }

    /// <summary>Sparse names/rates, zero-size/rate skips and direct overwrite/truncation remain unchanged.</summary>
    [Fact]
    public void SparseNamesRatesAndDirectOverwriteRemain()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = Bank([[], [0x80, 0x7F], [0, 0], [0, 0, 1], [1, 2], [1, 2]],
            [16, 8, 4, 16, 12, 16], [22050, 11025, 22050, 44100, 22050, 0]);
        var first = Path.Combine(output.Path, "bank", "001.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        File.WriteAllBytes(first, new byte[4096]);

        var result = KatExtractor.ExtractToWav(bank, "bank", output.Path);
        var single = KatExtractor.ExtractSingleToWav(bank, "bank", 3, output.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.SamplesWritten);
        Assert.Equal(SparseNames, Directory.GetFiles(Path.Combine(output.Path, "bank")).Order().Select(Path.GetFileName));
        Assert.Equal(48, new FileInfo(first).Length);
        Assert.Equal(11025, BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(first).AsSpan(24)));
        var third = Path.Combine(output.Path, "bank", "003.wav");
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(third).AsSpan(24)));
        Assert.Equal(Path.Combine(output.Path, "bank_003.wav"), single);
        Assert.NotNull(single);
        Assert.Equal(File.ReadAllBytes(third), File.ReadAllBytes(single));
    }

    /// <summary>Calls actual internal/public policy seams without substituting a decoder.</summary>
    private static string? Extract(Stream stream, bool batch, string destination, int expectedFiles,
        CancellationToken cancellationToken = default)
    {
        if (!batch)
        {
            return KatExtractor.ExtractSingleFromStream(stream, "bank", 0, destination, cancellationToken);
        }
        var result = KatExtractor.ExtractPreparedToWav(stream, "bank", destination, cancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expectedFiles, result.SamplesWritten);
        return expectedFiles == 0 ? null : Path.Combine(destination, "bank", "000.wav");
    }

    /// <summary>Uses the original unchanged byte-array decoder bodies as a bounded fixture parity oracle.</summary>
    private static short[] OriginalDecode(byte[] encoded, uint bits) => bits switch
    {
        4 => KatExtractor.DecodeAicaAdpcm(encoded),
        8 => KatExtractor.DecodePcm8(encoded),
        _ => KatExtractor.DecodePcm16(encoded)
    };

    /// <summary>Authors varied signed PCM/nibbles with nonzero and clamp-driving values.</summary>
    private static byte[] Pattern(int count)
    {
        var bytes = new byte[count];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)((index * 73 + 19) & 0xFF);
        }
        return bytes;
    }

    /// <summary>Builds only the small authored KAT table and explicitly supplied synthetic payloads.</summary>
    private static byte[] Bank(byte[][] payloads, uint[] bits, uint[]? rates = null)
    {
        var offset = 4 + payloads.Length * 44;
        var bytes = new byte[offset + payloads.Sum(payload => payload.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)payloads.Length);
        for (var index = 0; index < payloads.Length; index++)
        {
            var entry = bytes.AsSpan(4 + index * 44, 44);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)payloads[index].Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], rates?[index] ?? 22050);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[20..], bits[index]);
            payloads[index].CopyTo(bytes, offset);
            offset += payloads[index].Length;
        }
        return bytes;
    }

    /// <summary>Serializes only tiny expected PCM arrays through the unchanged exact writer.</summary>
    private static string Expected(short[] samples, string directory)
    {
        var path = Path.Combine(directory, "expected.wav");
        WavWriter.WritePcm16(path, 22050, 1, samples);
        return path;
    }

    /// <summary>Implements actual short-read/advertised-length mismatches and failures without recursive MemoryStream dispatch.</summary>
    private sealed class GuardedKatStream : MemoryStream
    {
        private readonly byte[] _bytes;
        private readonly long _reportedLength;
        private readonly int _payloadStart;
        private readonly int _maximumRead;

        internal GuardedKatStream(byte[] bytes, long reportedLength, int payloadStart, int maximumRead = 7)
            : base(bytes, false)
        {
            _bytes = bytes;
            _reportedLength = reportedLength;
            _payloadStart = payloadStart;
            _maximumRead = maximumRead;
        }

        internal int MaximumRequestedBytes { get; private set; }
        internal long PayloadBytesRead { get; private set; }
        internal int EofReads { get; private set; }
        internal long FailureOffset { get; init; } = long.MaxValue;
        internal IOException? Failure { get; init; }
        internal bool ReadFailureRaised { get; private set; }
        internal Action<long>? AfterRead { get; init; }
        public override long Length { get { _ = base.Length; return _reportedLength; } }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(!CanRead, this);
            MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
            Assert.InRange(buffer.Length, 0, 64 * 1024);
            if (buffer.IsEmpty)
            {
                return 0;
            }
            var before = Position;
            if (before >= FailureOffset)
            {
                ReadFailureRaised = true;
                throw Failure ?? new IOException("Unexpected selected KAT fixture failure.");
            }
            var count = (int)Math.Min(Math.Min(buffer.Length, _maximumRead), FailureOffset - before);
            var read = (int)Math.Min(count, Math.Max(0, _bytes.LongLength - before));
            if (read > 0)
            {
                _bytes.AsSpan((int)before, read).CopyTo(buffer);
            }
            Position = before + read;
            if (read == 0)
            {
                EofReads++;
            }
            if (before >= _payloadStart)
            {
                PayloadBytesRead += read;
            }
            if (read > 0)
            {
                AfterRead?.Invoke(Position);
            }
            return read;
        }

        public override int ReadByte()
        {
            Span<byte> value = stackalloc byte[1];
            return Read(value) == 0 ? -1 : value[0];
        }
    }
}

using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the actual VAB drain/count/write flow against the retained array decoder on small synthetic banks.</summary>
public sealed class VabBoundedPcmTests
{
    private static readonly string[] SparseNames = ["001.wav", "003.wav"];

    /// <summary>Predictors survive multiple mono-writer windows while original read requests stay bounded.</summary>
    /// <param name="batch">Whether the actual batch or selected-sample flow is exercised.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PredictorAcrossWindowsMatchesOriginalDecode(bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([64 * 1024 + 16]);
        var start = bank.Length - (64 * 1024 + 16);
        using var cursor = new GuardedBankStream(bank, bank.Length, start, 37);
        var destination = Path.Combine(output.Path, "actual");

        var actual = Extract(cursor, batch, destination, 32000, cancellationToken: TestContext.Current.CancellationToken);

        var expected = WriteExpected(bank.AsSpan(start), output.Path, 32000);
        Assert.Equal(batch ? Path.Combine(destination, "bank", "001.wav") : Path.Combine(destination, "bank_001.wav"), actual);
        Assert.NotNull(actual);
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.True(cursor.PayloadBytesRead > 64 * 1024 + 16);
        Assert.True(cursor.CanRead);
    }

    /// <summary>Empty partial blocks, end-marked blocks and ignored tails keep the original PCM timeline.</summary>
    /// <param name="size">The declared eight-byte-unit selected extent.</param>
    /// <param name="endBlock">The first complete end-marked block, or minus one.</param>
    [Theory]
    [InlineData(8, -1)]
    [InlineData(16, -1)]
    [InlineData(24, -1)]
    [InlineData(48, 0)]
    [InlineData(48, 1)]
    [InlineData(48, -1)]
    public void EndAndPartialTailRetainOriginalTimeline(int size, int endBlock)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([size], endBlock);
        var encoded = bank.AsSpan(bank.Length - size);
        var samples = SpuAdpcm.Decode(encoded);
        var single = VabExtractor.ExtractSingleToWav(bank, "bank", 1, Path.Combine(output.Path, "single"));
        var batch = VabExtractor.ExtractToWav(bank, "bank", Path.Combine(output.Path, "batch"));

        Assert.True(batch.Success, batch.ErrorMessage);
        Assert.Equal(samples.Length == 0 ? 0 : 1, batch.SamplesWritten);
        if (samples.Length == 0)
        {
            Assert.Null(single);
            Assert.False(Directory.Exists(Path.Combine(output.Path, "single")));
            Assert.False(Directory.Exists(Path.Combine(output.Path, "batch")));
            return;
        }
        Assert.NotNull(single);
        Assert.Equal(File.ReadAllBytes(WriteExpected(encoded, output.Path, 44100)), File.ReadAllBytes(single));
        var batchPath = Path.Combine(output.Path, "batch", "bank", "001.wav");
        Assert.Equal(File.ReadAllBytes(WriteExpected(encoded, output.Path, VabExtractor.DefaultSampleRate)),
            File.ReadAllBytes(batchPath));
    }

    /// <summary>An original cursor that ends after admission is decoded only through the actual ReadBytes-compatible prefix.</summary>
    /// <param name="actualBytes">Bytes available after metadata despite the unchanged advertised selected extent.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(16)]
    [InlineData(23)]
    [InlineData(40)]
    public void ShortSelectedReadUsesObservedPrefix(int actualBytes)
    {
        using var output = new AudioConversionTestDirectory();
        var complete = CreateBank([64]);
        var start = complete.Length - 64;
        var actual = complete[..(start + actualBytes)];
        foreach (var batch in new[] { false, true })
        {
            using var cursor = new GuardedBankStream(actual, complete.Length, start, 3);
            var destination = Path.Combine(output.Path, batch ? "batch" : "single");
            var path = batch
                ? Extract(cursor, true, destination, 0, allowEmpty: actualBytes < SpuAdpcm.BlockSize,
                    cancellationToken: TestContext.Current.CancellationToken)
                : VabExtractor.ExtractSingleToWavFromStream(cursor, "bank", 1, destination, 0,
                    TestContext.Current.CancellationToken);

            Assert.Equal(1, cursor.EofReads);
            Assert.True(cursor.CanRead);
            if (actualBytes < SpuAdpcm.BlockSize)
            {
                Assert.Null(path);
                Assert.False(Directory.Exists(destination));
                continue;
            }
            Assert.NotNull(path);
            Assert.Equal(File.ReadAllBytes(WriteExpected(actual.AsSpan(start), output.Path, 44100)),
                File.ReadAllBytes(path));
        }
    }

    /// <summary>An exact original failure after an early end marker still precedes output admission.</summary>
    /// <param name="batch">Whether the actual batch or selected-sample flow is exercised.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadFailureAfterEndMarkerPrecedesOutputAndRetainsException(bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([64 * 1024 + 16], 0);
        var start = bank.Length - (64 * 1024 + 16);
        var original = new IOException("Original failure after authored end marker.");
        using var cursor = new GuardedBankStream(bank, bank.Length, start, 251)
        {
            FailureOffset = start + 64 * 1024 + 3,
            Failure = original
        };
        var destination = Path.Combine(output.Path, "unopened");

        var failure = Assert.Throws<IOException>(() =>
            Extract(cursor, batch, destination, 0, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(original, failure);
        Assert.True(cursor.PayloadBytesRead > SpuAdpcm.BlockSize);
        Assert.False(Directory.Exists(destination));
        Assert.True(cursor.CanRead);
    }

    /// <summary>Cancellation at a selected read boundary preserves its token and precedes output creation.</summary>
    /// <param name="batch">Whether the actual batch or selected-sample flow is exercised.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringSelectedDrainPrecedesOutput(bool batch)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([64]);
        var start = bank.Length - 64;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new GuardedBankStream(bank, bank.Length, start)
        {
            AfterRead = position =>
            {
                if (position > start + SpuAdpcm.BlockSize)
                {
                    cancellation.Cancel();
                }
            }
        };
        var destination = Path.Combine(output.Path, "unopened");

        var failure = Assert.Throws<OperationCanceledException>(() =>
            Extract(cursor, batch, destination, 0, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(Directory.Exists(destination));
        Assert.True(cursor.CanRead);
    }

    /// <summary>Sparse original slots retain their names, packed offsets, authored rates and explicit overrides.</summary>
    /// <param name="rate">Zero requests the original tone-table interpretation.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(32000)]
    public void SparseNamesAndRatesRemainOriginal(int rate)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([16, 0, 32]);
        bank[0x820 + 2 * 32 + 4] = 72;

        var batch = VabExtractor.ExtractToWav(bank, "bank", output.Path, rate);
        var single = VabExtractor.ExtractSingleToWav(bank, "bank", 3, output.Path, rate);

        Assert.True(batch.Success, batch.ErrorMessage);
        Assert.Equal(2, batch.SamplesWritten);
        var files = Directory.GetFiles(Path.Combine(output.Path, "bank")).Order().ToArray();
        Assert.Equal(SparseNames, files.Select(Path.GetFileName));
        Assert.Equal(Path.Combine(output.Path, "bank_003.wav"), single);
        Assert.NotNull(single);
        Assert.Equal(File.ReadAllBytes(files[1]), File.ReadAllBytes(single));
        Assert.Equal(rate == 0 ? 44100 : rate, ReadRate(files[0]));
        Assert.Equal(rate == 0 ? 22050 : rate, ReadRate(files[1]));
    }

    /// <summary>A later original read failure retains earlier completed direct outputs without admitting the failed sample.</summary>
    [Fact]
    public void LaterSampleFailurePreservesEarlierDirectOutput()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([16, 48], 0);
        var start = bank.Length - 64;
        var original = new IOException("Original second sample failed.");
        using var cursor = new GuardedBankStream(bank, bank.Length, start)
        {
            FailureOffset = start + 16 + 32,
            Failure = original
        };

        var failure = Assert.Throws<IOException>(() =>
            VabExtractor.ExtractToWavFromStream(cursor, "bank", output.Path, 0, TestContext.Current.CancellationToken));

        Assert.Same(original, failure);
        Assert.Equal(File.ReadAllBytes(WriteExpected(bank.AsSpan(start, 16), output.Path, 44100)),
            File.ReadAllBytes(Path.Combine(output.Path, "bank", "001.wav")));
        Assert.False(File.Exists(Path.Combine(output.Path, "bank", "002.wav")));
        Assert.True(cursor.CanRead);
    }

    /// <summary>Streaming still overwrites the exact existing destination and truncates its previous longer contents.</summary>
    [Fact]
    public void DirectOverwriteKeepsExactExistingTargetName()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([16]);
        var path = Path.Combine(output.Path, "bank_001.wav");
        File.WriteAllBytes(path, new byte[4096]);

        Assert.Equal(path, VabExtractor.ExtractSingleToWav(bank, "bank", 1, output.Path));

        Assert.Equal(File.ReadAllBytes(WriteExpected(bank.AsSpan(bank.Length - 16), output.Path, 44100)),
            File.ReadAllBytes(path));
    }

    /// <summary>Moving the exact mono writer keeps standalone VAGp output equal to the original SPU array decoder.</summary>
    [Fact]
    public void MonoWriterMoveKeepsVagPcmBytes()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank([SpuAdpcm.BlockSize * 1173]);
        var encoded = bank.AsSpan(bank.Length - SpuAdpcm.BlockSize * 1173);
        var vag = new byte[48 + encoded.Length];
        "VAGp"u8.CopyTo(vag);
        BinaryPrimitives.WriteInt32BigEndian(vag.AsSpan(12), encoded.Length);
        BinaryPrimitives.WriteInt32BigEndian(vag.AsSpan(16), 28000);
        encoded.CopyTo(vag.AsSpan(48));

        var result = VagDecoder.ConvertToWav(vag, "standalone", output.Path, 0, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(File.ReadAllBytes(WriteExpected(encoded, output.Path, 28000)),
            File.ReadAllBytes(Path.Combine(output.Path, "standalone.wav")));
    }

    /// <summary>Invokes the real stream flow without changing public exception/result normalization.</summary>
    private static string? Extract(Stream stream, bool batch, string destination, int rate, bool allowEmpty = false,
        CancellationToken cancellationToken = default)
    {
        if (!batch)
        {
            return VabExtractor.ExtractSingleToWavFromStream(stream, "bank", 1, destination, rate, cancellationToken);
        }
        var result = VabExtractor.ExtractToWavFromStream(stream, "bank", destination, rate, cancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(allowEmpty ? 0 : 1, result.SamplesWritten);
        return allowEmpty ? null : Path.Combine(destination, "bank", "001.wav");
    }

    /// <summary>Authors predictor-dependent blocks with the existing layout-only VAB builder.</summary>
    private static byte[] CreateBank(int[] sizes, int endBlock = -1)
    {
        var bank = SfxTestBuilder.CreateVab(sizes);
        var offset = bank.Length - sizes.Sum();
        foreach (var size in sizes)
        {
            for (var index = 0; index < size / SpuAdpcm.BlockSize; index++)
            {
                var block = bank.AsSpan(offset + index * SpuAdpcm.BlockSize, SpuAdpcm.BlockSize);
                block[0] = (byte)(0x20 | index % 13);
                block[1] = index == endBlock ? SpuAdpcm.FlagEnd : SpuAdpcm.FlagLoopStart;
                for (var sample = 2; sample < block.Length; sample++)
                {
                    block[sample] = (byte)(0x21 + (index + sample) % 71);
                }
            }
            offset += size;
        }
        return bank;
    }

    /// <summary>Uses the unchanged array decoder and exact WAV serializer as the small-fixture parity oracle.</summary>
    private static string WriteExpected(ReadOnlySpan<byte> encoded, string directory, int rate)
    {
        var path = Path.Combine(directory, "expected.wav");
        WavWriter.WritePcm16(path, rate, 1, SpuAdpcm.Decode(encoded));
        return path;
    }

    /// <summary>Reads the serialized original mono rate independently from the RIFF header.</summary>
    private static int ReadRate(string path) => BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(path).AsSpan(24));

    /// <summary>Provides short reads, a fixed admission length and exact failures while rejecting whole-selected-buffer requests.</summary>
    private sealed class GuardedBankStream : MemoryStream
    {
        private readonly byte[] _bytes;
        private readonly long _reportedLength;
        private readonly int _payloadStart;
        private readonly int _maximumRead;

        /// <summary>Borrows the small fixture bytes while independently controlling actual and admitted extent.</summary>
        internal GuardedBankStream(byte[] bytes, long reportedLength, int payloadStart, int maximumRead = 7)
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
        internal Action<long>? AfterRead { get; init; }

        /// <summary>Preserves original length preflight even when fixture bytes end earlier.</summary>
        public override long Length { get { _ = base.Length; return _reportedLength; } }

        /// <summary>Routes array reads through the same request ceiling and failure observer.</summary>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Returns short reads without changing the exact injected original exception.</summary>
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
                throw Failure ?? new IOException("Unexpected fixture failure boundary.");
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

        /// <summary>Includes metadata single-byte reads in the same bounded stream observation.</summary>
        public override int ReadByte()
        {
            Span<byte> value = stackalloc byte[1];
            return Read(value) == 0 ? -1 : value[0];
        }
    }
}

using System.Buffers.Binary;
using System.Collections;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SeqStreamingResourceTests(TestPaths paths)
{
    [Fact]
    public void WaveHeader_AcceptsRiffBoundaryAndRejectsOverflowBeforeWriting()
    {
        const long maximumFrames = (uint.MaxValue - 36L) / 4;
        using var stream = new MemoryStream();
        WavWriter.WritePcm16Header(stream, 44100, 2, maximumFrames);
        var header = stream.ToArray();
        Assert.Equal(44, header.Length);
        Assert.Equal((uint)(maximumFrames * 4 + 36), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
        Assert.Equal((uint)(maximumFrames * 4), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40)));
        stream.SetLength(0);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WavWriter.WritePcm16Header(stream, 44100, 2, maximumFrames + 1));
        Assert.Equal(0, stream.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WavWriter.WritePcm16Header(stream, int.MaxValue, int.MaxValue, 1));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void WriteWave_RejectsUnrepresentableTimelineBeforeDurationSizedAllocationOrOutput()
    {
        var song = SilentSong(long.MaxValue);
        var bank = EmptyPlayableBank();
        using var destination = new ObservedStream();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<InvalidDataException>(() => SeqSynthesizer.WriteWave(destination, song, bank, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("RIFF", error.Message);
        Assert.Equal(0, destination.Length);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1_000_000);
        Assert.Throws<InvalidDataException>(() => SeqSynthesizer.Render(song, bank, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WriteWave_CancellationImmediatelyAfterPcmWriteStopsWithoutNextBlock()
    {
        using var cancellation = new CancellationTokenSource();
        using var destination = new ObservedStream(cancellation);
        Assert.Throws<OperationCanceledException>(() =>
            SeqSynthesizer.WriteWave(destination, SilentSong(48), EmptyPlayableBank(), cancellationToken: cancellation.Token));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(44 + 8192 * 4, destination.Length);
        Assert.Equal(1, destination.PcmWrites);
    }

    [Fact]
    public void WriteWave_PreCanceledTokenWritesNothing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var destination = new ObservedStream();
        var song = SilentSong(0);
        var bank = EmptyPlayableBank();
        Assert.Throws<OperationCanceledException>(() =>
            SeqSynthesizer.WriteWave(destination, song, bank, cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => SeqSynthesizer.Render(song, bank, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => bank.GetPcm(1, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => VabProgramSet.DecodeWithLoop(new byte[16], cancellation.Token));
        Assert.Equal(0, destination.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransactionalWave_FirstPcmBlockCancelOrIoFailurePreservesDestinationAndSources(bool ioFailure)
    {
        var root = RepositoryOutputRoot();
        var scratch = Path.Combine(root, "seq-stream-publication-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var source = Path.Combine(scratch, "song.seq");
            var companion = Path.Combine(scratch, "song.vab");
            var output = Path.Combine(scratch, "song.wav");
            byte[] songBytes = [1, 2, 3];
            byte[] bankBytes = [4, 5, 6, 7];
            File.WriteAllBytes(source, songBytes);
            File.WriteAllBytes(companion, bankBytes);
            WavWriter.WritePcm16(output, 44100, 2, [1, -2, 3, -4]);
            var originalWave = File.ReadAllBytes(output);
            using var cancellation = new CancellationTokenSource();
            long stagedBytes = 0;
            var error = Record.Exception(() => TransactionalOutputFile.WriteTransactionally(
                output, [source, companion], stagedPath =>
                {
                    using var file = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write);
                    using var observed = new ObservedStream(ioFailure ? null : cancellation, file,
                        () =>
                        {
                            stagedBytes = file.Length;
                            if (ioFailure)
                            {
                                throw new IOException("Injected PCM destination failure");
                            }
                        });
                    SeqSynthesizer.WriteWave(observed, SilentSong(48), EmptyPlayableBank(), cancellationToken: cancellation.Token);
                }, cancellation.Token));

            if (ioFailure)
            {
                Assert.IsType<IOException>(error);
            }
            else
            {
                Assert.IsType<OperationCanceledException>(error);
            }

            Assert.Equal(44 + 8192 * 4, stagedBytes);
            Assert.Equal(originalWave, File.ReadAllBytes(output));
            Assert.Equal(songBytes, File.ReadAllBytes(source));
            Assert.Equal(bankBytes, File.ReadAllBytes(companion));
            Assert.Empty(Directory.GetFiles(scratch, "*.tmp"));
            Assert.Equal(3, Directory.GetFiles(scratch).Length);
        }
        finally
        {
            Assert.Equal(root, Path.GetDirectoryName(Path.GetFullPath(scratch)));
            Assert.StartsWith("seq-stream-publication-", Path.GetFileName(scratch));
            Directory.Delete(scratch, true);
        }
    }

    [Fact]
    public async Task WriteWave_CancellationAfterPlanningEntryStopsBeforeOutput()
    {
        using var cancellation = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var destination = new ObservedStream();
        // Gate a small song's event accessor so cancellation occurs after entry,
        // without a long fallback render if a cancellation check regresses.
        var song = SilentSong(48);
        song = new SeqFile
        {
            Resolution = song.Resolution,
            InitialTempoMicroseconds = song.InitialTempoMicroseconds,
            TimeSignatureNumerator = 4,
            TimeSignatureDenominatorPower = 2,
            Events = new GatedEvents(song.Events, entered, release)
        };
        var bank = EmptyPlayableBank();
        var render = Task.Run(() => SeqSynthesizer.WriteWave(destination, song, bank, cancellationToken: cancellation.Token), CancellationToken.None);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken), "Renderer did not enter event planning.");
            await cancellation.CancelAsync();
            release.Set();
            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await render.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(0, destination.Length);
        }
        finally
        {
            await cancellation.CancelAsync();
            release.Set();
            // Join the exact owned, short-fixture task before disposing its resources.
            try
            {
                await render;
            }
            catch (OperationCanceledException)
            {
                // Cancellation is expected; await the worker before disposing its resources.
            }
        }
    }

    [Fact]
    public void CitySong_StreamsFullSeventeenMinuteTimelineWithBoundedManagedAllocation()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, "Apocalypse (1998-11-17, PSX - Final)", "CD");
        var songPath = Path.Combine(directory, "city.seq");
        var bankPath = Path.Combine(directory, "city.vab");
        Assert.SkipWhen(!File.Exists(songPath) || !File.Exists(bankPath), "Exact city song/bank unavailable");
        var songBytes = File.ReadAllBytes(songPath);
        var bankBytes = File.ReadAllBytes(bankPath);
        var songHash = SHA256.HashData(songBytes);
        var bankHash = SHA256.HashData(bankBytes);
        Assert.Equal("5FC5D4BB543401A4B8F773887A2E93118B104CA64557AB02DEB41DCDC4B62BEA", Convert.ToHexString(songHash));
        var song = Assert.IsType<SeqFile>(SeqFile.Parse(songBytes, cancellationToken: TestContext.Current.CancellationToken));
        var bank = Assert.IsType<VabProgramSet>(VabProgramSet.Parse(bankBytes));
        using var destination = new ObservedStream();
        var allocated = GC.GetAllocatedBytesForCurrentThread();

        var frames = SeqSynthesizer.WriteWave(destination, song, bank, cancellationToken: TestContext.Current.CancellationToken);

        var bytesAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        const int expectedFrames = 46_369_078;
        Assert.Equal(expectedFrames, frames);
        Assert.Equal(44L + expectedFrames * 4L, destination.Length);
        Assert.Equal((uint)(expectedFrames * 4L),
            BinaryPrimitives.ReadUInt32LittleEndian(destination.Header.AsSpan(40)));
        Assert.InRange(bytesAllocated, 0, 64 * 1024 * 1024L);
        Assert.InRange(destination.MaximumWrite, 1, 8192 * 4);
        Assert.True(destination.PcmWrites > 5000);
        Assert.True(destination.FirstTwentySecondsEnergy / (20 * 44100 * 2L) > 100);
        Assert.Equal(songHash, SHA256.HashData(File.ReadAllBytes(songPath)));
        Assert.Equal(bankHash, SHA256.HashData(File.ReadAllBytes(bankPath)));
        Assert.Equal(songHash, SHA256.HashData(songBytes));
        Assert.Equal(bankHash, SHA256.HashData(bankBytes));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"city.seq: {frames} frames, {destination.Length} WAV bytes, {bytesAllocated} managed bytes allocated, " +
            $"{destination.PcmWrites} PCM writes, SHA256 {destination.CompleteHash()}");
    }

    private static SeqFile SilentSong(long endTick)
    {
        return new SeqFile
        {
            Resolution = 480,
            InitialTempoMicroseconds = 500_000,
            TimeSignatureNumerator = 4,
            TimeSignatureDenominatorPower = 2,
            Events = [new SeqEvent(endTick, SeqEventType.EndOfTrack, 0, 0, 0)]
        };
    }

    private static VabProgramSet EmptyPlayableBank()
    {
        var bytes = new byte[0xA20 + 512];
        "pBAV"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x16), 1);
        return Assert.IsType<VabProgramSet>(VabProgramSet.Parse(bytes));
    }

    private static string RepositoryOutputRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        throw new DirectoryNotFoundException("Repository TestOutput root was not found.");
    }

    private sealed class GatedEvents(
        IReadOnlyList<SeqEvent> events,
        ManualResetEventSlim entered,
        ManualResetEventSlim release)
        : IReadOnlyList<SeqEvent>
    {
        public int Count => events.Count;

        public SeqEvent this[int index]
        {
            get
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5)))
                {
                    throw new TimeoutException("Test did not release the renderer's event gate.");
                }

                return events[index];
            }
        }

        public IEnumerator<SeqEvent> GetEnumerator()
        {
            return events.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    private sealed class ObservedStream(
        CancellationTokenSource? cancelOnPcm = null,
        Stream? forward = null,
        Action? afterPcm = null) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _length;
        public byte[] Header { get; } = new byte[44];
        public int PcmWrites { get; private set; }
        public int MaximumWrite { get; private set; }
        public long FirstTwentySecondsEnergy { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            forward?.Write(buffer);
            MaximumWrite = Math.Max(MaximumWrite, buffer.Length);
            _hash.AppendData(buffer);
            var headerBytes = (int)Math.Min(buffer.Length, Math.Max(0, 44 - _length));
            if (headerBytes > 0)
            {
                buffer[..headerBytes].CopyTo(Header.AsSpan((int)_length));
            }

            var pcm = buffer[headerBytes..];
            var pcmPosition = Math.Max(0, _length - 44);
            var energyBytes = (int)Math.Min(pcm.Length, Math.Max(0, 20 * 44100 * 4L - pcmPosition));
            for (var i = 0; i + 1 < energyBytes; i += 2)
            {
                FirstTwentySecondsEnergy += Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]));
            }

            _length += buffer.Length;
            if (!pcm.IsEmpty)
            {
                PcmWrites++;
                cancelOnPcm?.Cancel();
                afterPcm?.Invoke();
            }
        }

        public string CompleteHash()
        {
            return Convert.ToHexString(_hash.GetHashAndReset());
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
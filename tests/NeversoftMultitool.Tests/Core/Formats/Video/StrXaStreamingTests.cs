using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Compares streamed XA conversion with the independent byte decoder and pins interruption boundaries.</summary>
public sealed class StrXaStreamingTests
{
    private const int SectorBytes = 2336;
    private const int SamplesPerSector = 18 * 8 * 28;
    private const int WaveHeaderBytes = 44;
    private static readonly string[] ChannelNames = ["ch02.wav", "ch05.wav", "ch07.wav", "ch11.wav"];

    /// <summary>Every channel matches the byte decoder's PCM, format and predictor history across interleaved sectors,
    /// with channels that switch between mono and stereo played as stereo.</summary>
    /// <param name="riff">Whether normalized sectors are wrapped in RIFF/CDXA.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterleavedChannelsMatchReferenceFormatsAndHistory(bool riff)
    {
        var normalized = MultiChannelVideo();
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var scratch = new ScratchDirectories();
        Assert.True(ConvertReference(data, scratch.Expected).Success);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var selected = StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(scratch.Actual, "audio", "ch02.wav"), selected);
        Assert.Equal(ChannelNames, Directory.GetFiles(Path.Combine(scratch.Actual, "audio"), "*.wav")
            .Select(Path.GetFileName).Order(StringComparer.Ordinal));
        AssertChannel(scratch, "ch02.wav", sampleRate: 18900, channels: 2, samples: 3 * SamplesPerSector,
            secondSector: 2 * SamplesPerSector);
        AssertChannel(scratch, "ch05.wav", sampleRate: 18900, channels: 2, samples: 2 * SamplesPerSector,
            secondSector: SamplesPerSector);
        AssertChannel(scratch, "ch07.wav", sampleRate: 37800, channels: 2, samples: 3 * SamplesPerSector,
            secondSector: SamplesPerSector);
        AssertChannel(scratch, "ch11.wav", sampleRate: 37800, channels: 1, samples: 2 * SamplesPerSector,
            secondSector: SamplesPerSector);
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
        Assert.Equal(0, reader.ReadNextFrame(cancellationToken: TestContext.Current.CancellationToken)!.FrameNumber);
    }

    /// <summary>A single XA channel keeps the flat audio.wav output name and identical PCM for either sector layout.</summary>
    /// <param name="riff">Whether input uses RIFF/CDXA sectors.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleChannelKeepsFlatOutputAndExactWaveBytes(bool riff)
    {
        var normalized = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), Audio(9, 0x05, 0x21),
            StrStreamTestFixture.Video(1), Audio(9, 0x04, 0x00));
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var scratch = new ScratchDirectories();
        Assert.True(ConvertReference(data, scratch.Expected).Success);
        using var input = new StrObservedStream(data) { MaximumRead = 3 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var selected = StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(selected);
        Assert.Equal(Path.Combine(scratch.Actual, "audio.wav"), selected);
        Assert.Equal(selected, Assert.Single(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories)));
        var expected = File.ReadAllBytes(Path.Combine(scratch.Expected, "audio.wav"));
        Assert.Equal(expected, File.ReadAllBytes(selected));
        AssertWaveFormatAndHistory(expected, sampleRate: 18900, channels: 2, samples: 3 * SamplesPerSector,
            secondSector: SamplesPerSector);
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
    }

    /// <summary>A channel whose sectors change sample rate gives no audio, keeping the video-only fallback.</summary>
    [Fact]
    public void ChangedSampleRateKeepsVideoOnlyFallback()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), Audio(9, 0x01, 0x21),
            StrStreamTestFixture.Video(1), Audio(9, 0x05, 0x00));
        using var scratch = new ScratchDirectories();
        using var input = new StrObservedStream(data);
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var selected = StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(selected);
        Assert.Empty(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories));
        Assert.False(input.WasDisposed);
    }

    /// <summary>Canceling the first XA header stops scanning before any audio output and leaves input ownership unchanged.</summary>
    [Fact]
    public void HeaderScanCancellationStopsBeforeCreatingAudioOutput()
    {
        using var scratch = new ScratchDirectories();
        using var input = new StrObservedStream(SingleChannelVideo()) { HeadersOnly = true };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        long bytesAtCancellation = -1;
        input.AfterRead = () =>
        {
            if (bytesAtCancellation < 0 && input.Position > SectorBytes && input.Position <= SectorBytes + 40)
            {
                bytesAtCancellation = input.BytesRead;
                cancellation.Cancel();
            }
        };

        var error = Assert.ThrowsAny<OperationCanceledException>(() => StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(bytesAtCancellation > 0);
        Assert.Equal(bytesAtCancellation, input.BytesRead);
        Assert.False(Directory.Exists(scratch.Actual));
        Assert.InRange(input.MaximumRequest, 1, 40);
        Assert.False(input.WasDisposed);
    }

    /// <summary>The first sector reaches WAV before the second is read; interrupted reads retain it and stop further input.</summary>
    /// <param name="ioFailure">Whether the second payload read throws an I/O error instead of canceling the job.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PcmPassInterruptionRetainsPriorOutputAndStopsReading(bool ioFailure)
    {
        using var scratch = new ScratchDirectories();
        using var input = new StrObservedStream(SingleChannelVideo());
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new IOException("Synthetic XA source read failure.");
        long bytesAtInterruption = -1;
        input.AfterRead = () =>
        {
            // Normalized sector three is the second audio sector; full-payload reads end at this boundary.
            if (bytesAtInterruption < 0 && input.Position == 4L * SectorBytes)
            {
                bytesAtInterruption = input.BytesRead;
                if (ioFailure)
                {
                    throw failure;
                }

                cancellation.Cancel();
            }
        };

        if (ioFailure)
        {
            var error = Assert.Throws<IOException>(() => StrConverter.PrepareAudio(reader, scratch.Actual,
                cancellationToken: cancellation.Token));
            Assert.Same(failure, error);
        }
        else
        {
            var error = Assert.ThrowsAny<OperationCanceledException>(() => StrConverter.PrepareAudio(reader, scratch.Actual,
                cancellationToken: cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }

        Assert.True(bytesAtInterruption > 0);
        Assert.Equal(bytesAtInterruption, input.BytesRead);
        var output = Assert.Single(Directory.GetFiles(scratch.Actual, "*.wav", SearchOption.AllDirectories));
        var retained = File.ReadAllBytes(output);
        Assert.Equal(WaveHeaderBytes + SamplesPerSector * sizeof(short), retained.Length);
        Assert.NotEqual((short)0, BinaryPrimitives.ReadInt16LittleEndian(retained.AsSpan(WaveHeaderBytes)));
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Invalid duplicated subheaders retain the legacy video-only result, including any unused raw fallback WAV.</summary>
    /// <param name="audioSectorCount">One sector rejects raw decoding; four have the legacy raw sound-group alignment.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void MalformedSubheadersPreserveLegacyFallbackAndNullSelection(int audioSectorCount)
    {
        var sectors = Enumerable.Range(0, audioSectorCount).Select(_ => Audio(7, 0x01, 0x21)).ToArray();
        sectors[0][4] ^= 1;
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), StrStreamTestFixture.Join(sectors));
        using var scratch = new ScratchDirectories();
        var reference = ConvertReference(data, scratch.Expected);
        Assert.Equal(audioSectorCount == 4, reference.Success);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var selected = StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(selected);
        var expectedFiles = Directory.GetFiles(scratch.Expected, "*.wav");
        var actualFiles = Directory.GetFiles(scratch.Actual, "*.wav");
        Assert.Equal(expectedFiles.Select(Path.GetFileName), actualFiles.Select(Path.GetFileName));
        if (audioSectorCount == 4)
        {
            Assert.Equal(File.ReadAllBytes(Assert.Single(expectedFiles)), File.ReadAllBytes(Assert.Single(actualFiles)));
        }
        else
        {
            Assert.Empty(actualFiles);
        }

        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
    }

    /// <summary>An output path conflict retains the existing null result and does not overwrite the conflicting file.</summary>
    [Fact]
    public void OutputDirectoryConflictReturnsNullWithoutReplacingExistingFile()
    {
        using var scratch = new ScratchDirectories();
        Directory.CreateDirectory(scratch.Actual);
        var conflict = Path.Combine(scratch.Actual, "audio");
        File.WriteAllText(conflict, "existing output sentinel");
        using var input = new StrObservedStream(MultiChannelVideo());
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);

        var selected = StrConverter.PrepareAudio(reader, scratch.Actual,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(selected);
        Assert.Equal("existing output sentinel", File.ReadAllText(conflict));
        Assert.Empty(Directory.GetFiles(scratch.Actual, "*.wav", SearchOption.AllDirectories));
        Assert.False(input.WasDisposed);
    }

    /// <summary>Builds four channels in nonnumeric arrival order: channel 2 turns from mono to stereo and channel 7
    /// from stereo to mono, each at one rate, while channels 5 and 11 keep their coding.</summary>
    private static byte[] MultiChannelVideo()
    {
        return StrStreamTestFixture.Join(StrStreamTestFixture.Video(0),
            Audio(7, 0x01, 0x21), Audio(2, 0x04, 0x43), Audio(11, 0x00, 0x32), Audio(5, 0x05, 0x65),
            StrStreamTestFixture.Video(1),
            Audio(2, 0x05, 0x00), Audio(7, 0x00, 0x00), Audio(5, 0x05, 0x00), Audio(11, 0x00, 0x00));
    }

    /// <summary>Places three audio sectors between video sectors so cancellation can target the second PCM input.</summary>
    private static byte[] SingleChannelVideo()
    {
        return StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), Audio(2, 0x01, 0x21),
            StrStreamTestFixture.Video(1), Audio(2, 0x01, 0x00),
            StrStreamTestFixture.Video(2), Audio(2, 0x01, 0x43));
    }

    /// <summary>Creates valid duplicated XA headers and filter-one sound groups whose predictor history crosses sectors.</summary>
    private static byte[] Audio(byte channel, byte coding, byte packedSamples)
    {
        var sector = new byte[SectorBytes];
        sector[0] = 1;
        sector[1] = channel;
        sector[2] = 0x64;
        sector[3] = coding;
        sector.AsSpan(0, 4).CopyTo(sector.AsSpan(4));
        for (var group = 0; group < 18; group++)
        {
            var offset = 8 + group * 128;
            sector.AsSpan(offset, 16).Fill(0x14); // Filter 1, range 4: nonzero, unclipped retained history.
            sector.AsSpan(offset + 16, 112).Fill(packedSamples);
        }

        return sector;
    }

    /// <summary>Runs the unchanged aggregate byte decoder as the compatibility reference.</summary>
    private static AudioConvertResult ConvertReference(byte[] data, string directory)
    {
        Directory.CreateDirectory(directory);
        return XaDecoder.ConvertToWav(StrDemuxer.ExtractAudioSectors(data), "audio", directory);
    }

    /// <summary>Compares complete WAV bytes and checks the channel's independently declared format.</summary>
    private static void AssertChannel(ScratchDirectories scratch, string name, int sampleRate, int channels,
        int samples, int secondSector)
    {
        var expected = File.ReadAllBytes(Path.Combine(scratch.Expected, "audio", name));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(scratch.Actual, "audio", name)));
        AssertWaveFormatAndHistory(expected, sampleRate, channels, samples, secondSector);
    }

    /// <summary>Checks standard PCM header fields and a nonzero first sample carried into the zero-input second sector.
    /// A mono sector of a stereo channel fills twice its samples, once per side.</summary>
    /// <param name="wave">The complete WAV.</param>
    /// <param name="sampleRate">The expected rate.</param>
    /// <param name="channels">The expected interleaved channel count.</param>
    /// <param name="samples">The expected interleaved samples.</param>
    /// <param name="secondSector">The interleaved sample where the second sector begins.</param>
    private static void AssertWaveFormatAndHistory(byte[] wave, int sampleRate, int channels, int samples,
        int secondSector)
    {
        Assert.Equal(sampleRate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(samples * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(WaveHeaderBytes + samples * sizeof(short), wave.Length);
        Assert.NotEqual((short)0,
            BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(WaveHeaderBytes + secondSector * sizeof(short))));
    }

    /// <summary>Owns only two named scratch descendants of a unique TestOutput directory.</summary>
    private sealed class ScratchDirectories : IDisposable
    {
        private readonly VideoConversionTestDirectory _owner = new();

        /// <summary>Chooses reference and actual output paths without creating the conversion scratch directories.</summary>
        internal ScratchDirectories()
        {
            Expected = Path.Combine(_owner.Path, "expected");
            Actual = Path.Combine(_owner.Path, "actual");
        }

        /// <summary>The independent byte decoder's scratch directory.</summary>
        internal string Expected { get; }

        /// <summary>The streaming converter's scratch directory.</summary>
        internal string Actual { get; }

        /// <summary>Removes exact test-owned descendants after verifying resolved containment, then retires the empty owner.</summary>
        public void Dispose()
        {
            DeleteOwned(Expected);
            DeleteOwned(Actual);
            _owner.Dispose();
        }

        /// <summary>Checks one fully resolved scratch path before recursively deleting only that owned directory.</summary>
        private void DeleteOwned(string directory)
        {
            var target = Path.GetFullPath(directory);
            var prefix = Path.GetFullPath(_owner.Path) + Path.DirectorySeparatorChar;
            Assert.StartsWith(prefix, target, StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
        }
    }
}

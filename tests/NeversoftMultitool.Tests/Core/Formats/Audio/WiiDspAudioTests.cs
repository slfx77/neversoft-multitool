using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class WiiDspAudioTests(TestPaths paths)
{
    private const string DownhillJamWiiBuild =
        "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";

    private const string ProvingGroundWiiBuild =
        "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";

    [Fact]
    public void Probe_ValidatesHeaderPayloadAndReportsDuration()
    {
        var data = BuildDsp([-7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6]);

        var probe = WiiDspAudio.Probe(data, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.Equal(14, probe.SampleCount);
        Assert.Equal(32_000, probe.SampleRate);
        Assert.False(probe.IsLooping);
        Assert.Equal(14d / 32_000, probe.DurationSeconds, 12);
    }

    [Fact]
    public void Decode_UsesNintendoPredictorScaleMath()
    {
        int[] nibbles = [-7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6];
        var data = BuildDsp(nibbles);

        var samples = WiiDspAudio.Decode(data, TestContext.Current.CancellationToken);

        Assert.Equal(nibbles.Select(static value => (short)(value * 2048)), samples);
    }

    [Fact]
    public void Decode_HonoursPredictorCoefficientsAndInitialHistory()
    {
        var data = BuildDsp(Enumerable.Repeat(0, 14).ToArray());
        // Predictor 1, scale 1, c1=1.0, c2=0.0 in DSP's Q11 domain.
        data[WiiDspAudio.HeaderSize] = 0x10;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x3E, 2), 0x10);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x20, 2), 2048);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x22, 2), 0);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x40, 2), 1234);

        var samples = WiiDspAudio.Decode(data, TestContext.Current.CancellationToken);

        Assert.All(samples, sample => Assert.Equal((short)1234, sample));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(-1, 0)]
    [InlineData(3, 2)]
    [InlineData(-3, -1)]
    public void Decode_RoundsHalfWayPredictorTermsTowardPositiveInfinity(
        short initialHistory, short expectedSample)
    {
        var data = BuildDsp([0]);
        SetFramePredictorScale(data, 0, 0x10);
        SetCoefficients(data, 1, 1024, 0);
        SetInitialHistories(data, initialHistory, 0);

        // (1024 + 1024*h1) >> 11 is floor(h1/2 + 1/2), including for h1<0.
        Assert.Equal(new[] { expectedSample }, WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(7, 32767, 16384, 8192)]
    [InlineData(-8, -32768, -16384, -8192)]
    public void Decode_SaturatesBothSignsAndFeedsBackTheClampedSample(
        int firstNibble, short firstSample, short secondSample, short thirdSample)
    {
        var data = BuildDsp([firstNibble, 0, 0]);
        SetFramePredictorScale(data, 0, 0x1F);
        SetCoefficients(data, 1, 1024, 0);

        // At scale 32768, the first input is 229376 or -262144 and must saturate.
        // The next zero inputs halve the CLAMPED history, using DSP half-up rounding.
        Assert.Equal(new[] { firstSample, secondSample, thirdSample }, WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(7, 32767, 32767)]
    [InlineData(-8, -32768, -32768)]
    public void Decode_UsesWideAccumulatorBeforeSaturation(
        int nibble, short initialHistory, short expectedSample)
    {
        var data = BuildDsp([nibble]);
        SetFramePredictorScale(data, 0, 0x1F);
        SetCoefficients(data, 1, 32767, 32767);
        SetInitialHistories(data, initialHistory, initialHistory);

        // Before Q11 division, 2*32767*h + nibble*32768*2048 + 1024 is
        // 2617115650 or -2684288000. Both exceed the signed 32-bit domain,
        // their signs must survive accumulation before final PCM16 saturation.
        Assert.Equal(new[] { expectedSample }, WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decode_HonoursBothSignedInitialHistoriesAndTheirUpdateOrder()
    {
        var data = BuildDsp([0, 0, 0, 0]);
        SetFramePredictorScale(data, 0, 0x10);
        SetCoefficients(data, 1, 2048, -1024);
        SetInitialHistories(data, 100, -40);

        // h1 - h2/2: 100-(-40)/2=120, 120-100/2=70,
        // 70-120/2=10, then 10-70/2=-25. All four terms are exact integers.
        Assert.Equal(new short[] { 120, 70, 10, -25 }, WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decode_ChangesPredictorAndScaleAcrossFramesWithoutResettingHistories()
    {
        var nibbles = Enumerable.Range(-7, 14)
            .Concat(Enumerable.Repeat(0, 14))
            .Concat(Enumerable.Repeat(1, 14))
            .ToArray();
        var data = BuildDsp(nibbles);
        SetFramePredictorScale(data, 0, 0x00);
        SetFramePredictorScale(data, 1, 0x10);
        SetFramePredictorScale(data, 2, 0x21);
        SetCoefficients(data, 1, 0, 2048);
        SetCoefficients(data, 2, 2048, 0);

        // Frame 0 emits -7..6 directly. Frame 1 copies h2, alternating 5,6.
        // Frame 2 adds scale-2 inputs to h1, producing 8,10,...,34.
        var expected = Enumerable.Range(-7, 14).Select(static value => (short)value)
            .Concat(Enumerable.Range(0, 14).Select(static index => (short)(5 + index % 2)))
            .Concat(Enumerable.Range(1, 14).Select(static index => (short)(6 + 2 * index)))
            .ToArray();

        Assert.Equal(expected, WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decode_PartialFinalFrameStopsAtAuthoredSampleCountDespiteNonzeroPadding()
    {
        var data = BuildDsp([.. Enumerable.Repeat(1, 14), 2]);
        var finalFrameOffset = WiiDspAudio.HeaderSize + 8;
        data[finalFrameOffset + 1] |= 0x0F; // Unused low nibble is -1, not silence.
        data.AsSpan(finalFrameOffset + 2, 6).Fill(0x87); // Remaining padding is -8,7.

        var probe = WiiDspAudio.Probe(data, TestContext.Current.CancellationToken);
        Assert.NotNull(probe);
        Assert.Equal(15, probe.SampleCount);
        Assert.Equal(Enumerable.Repeat((short)2048, 14).Append((short)4096), WiiDspAudio.Decode(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Decode_RejectsInvalidPredictorInALaterFrame()
    {
        var data = BuildDsp(Enumerable.Repeat(0, 28).ToArray());
        SetFramePredictorScale(data, 1, 0x80);

        Assert.Null(WiiDspAudio.Probe(data, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => WiiDspAudio.Decode(data, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Probe_RejectsBrokenIndependentIdentities(int mutation)
    {
        var data = BuildDsp(Enumerable.Repeat(0, 14).ToArray());
        switch (mutation)
        {
            case 1:
                Array.Resize(ref data, data.Length - 1); // Truncated payload.
                break;
            case 2:
                data[0x3F] ^= 1; // Header predictor/scale no longer matches frame zero.
                break;
            case 3:
                data[WiiDspAudio.HeaderSize] = 0x80; // Predictor index 8 is invalid.
                data[0x3F] = 0x80;
                break;
        }

        Assert.Null(WiiDspAudio.Probe(data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ConvertToWav_WritesMonoPcmAndPreservesExistingOutputOnInvalidInput()
    {
        using var temp = new TempDirectory();
        var data = BuildDsp(Enumerable.Range(-7, 14).ToArray());

        var result = WiiDspAudio.ConvertToWav(data, "stream", temp.Path, TestContext.Current.CancellationToken);
        var outputPath = Path.Combine(temp.Path, "stream.wav");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(RiffWaveReader.TryRead(File.ReadAllBytes(outputPath), out var wave));
        Assert.Equal(32_000, wave.SampleRate);
        Assert.Equal(1, wave.Channels);

        var original = File.ReadAllBytes(outputPath);
        var invalid = WiiDspAudio.ConvertToWav(data[..^1], "stream", temp.Path, TestContext.Current.CancellationToken);
        Assert.True(invalid.Skipped);
        Assert.Equal(original, File.ReadAllBytes(outputPath));
    }

    [Fact]
    public void SharedDispatchDurationAndFormatProbe_RecognizeExtensionlessDsp()
    {
        using var temp = new TempDirectory();
        var data = BuildDsp(Enumerable.Repeat(0, 14).ToArray());
        var filePath = Path.Combine(temp.Path, "fallwater");
        File.WriteAllBytes(filePath, data);

        var converted = HandheldAudioFormatSupport.ConvertToWav("DSP", data, "shared", temp.Path, TestContext.Current.CancellationToken);
        var duration = AudioDurationProbe.Probe("DSP", data);
        var format = FormatProbe.ProbeAudio(filePath);

        Assert.NotNull(converted);
        Assert.True(converted.Success, converted.ErrorMessage);
        Assert.Equal(14d / 32_000, duration!.Value, 12);
        Assert.Equal(FormatProbe.FormatSupport.Supported, format.Support);
        Assert.Equal("Nintendo DSP-ADPCM", format.FormatName);
    }

    [CorpusFact]
    public void Probe_AllWiiExtensionlessStreams_ConsumesTheExactCorpus()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = paths.FindSampleFiles(DownhillJamWiiBuild, "*")
            .Concat(paths.FindSampleFiles(ProvingGroundWiiBuild, "*"))
            .Where(static path => string.IsNullOrEmpty(Path.GetExtension(path)))
            .Where(static path => WiiDspAudio.IsWiiDsp(File.ReadAllBytes(path)))
            .ToArray();

        Assert.Equal(6578, files.Length);
        Assert.All(files, file =>
        {
            var data = File.ReadAllBytes(file);
            var probe = WiiDspAudio.Probe(data);
            Assert.NotNull(probe);
            Assert.Equal(data.Length,
                WiiDspAudio.HeaderSize + (probe.SampleCount + 13L) / 14 * 8);
        });
    }

    private static byte[] BuildDsp(int[] nibbles)
    {
        if (nibbles.Length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nibbles));
        }

        var frameCount = checked((int)((nibbles.Length + 13L) / 14));
        var data = new byte[checked(WiiDspAudio.HeaderSize + frameCount * 8)];
        BinaryPrimitives.WriteUInt32BigEndian(data, (uint)nibbles.Length);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), checked((uint)frameCount * 16));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 32_000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x0C), 0);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x0E), 0);
        for (var frame = 0; frame < frameCount; frame++)
        {
            SetFramePredictorScale(data, frame, 0x0B);
        }

        for (var index = 0; index < nibbles.Length; index++)
        {
            if (nibbles[index] is < -8 or > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(nibbles), "DSP fixtures require signed four-bit inputs.");
            }

            var nibble = nibbles[index] & 0x0F;
            var frameSample = index % 14;
            var byteOffset = WiiDspAudio.HeaderSize + index / 14 * 8 + 1 + frameSample / 2;
            if ((frameSample & 1) == 0)
            {
                data[byteOffset] = (byte)(nibble << 4);
            }
            else
            {
                data[byteOffset] |= (byte)nibble;
            }
        }

        return data;
    }

    private static void SetFramePredictorScale(byte[] data, int frameIndex, byte predictorScale)
    {
        data[WiiDspAudio.HeaderSize + frameIndex * 8] = predictorScale;
        if (frameIndex == 0)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x3E, 2), predictorScale);
        }
    }

    private static void SetCoefficients(byte[] data, int predictor, short coefficient1, short coefficient2)
    {
        var coefficientOffset = 0x1C + predictor * 4;
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(coefficientOffset, 2), coefficient1);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(coefficientOffset + 2, 2), coefficient2);
    }

    private static void SetInitialHistories(byte[] data, short history1, short history2)
    {
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x40, 2), history1);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(0x42, 2), history2);
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly string _outputRoot;

        public TempDirectory()
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(
                       System.IO.Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
            {
                repository = repository.Parent;
            }

            Assert.NotNull(repository);
            _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(repository.FullName, "TestOutput"));
            Path = System.IO.Path.Combine(_outputRoot, $"nmt-wii-dsp-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            // Cleanup owns only the unique direct child created by this fixture.
            Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)));
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
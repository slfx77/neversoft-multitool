using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class LatePlatformAudioTests(TestPaths paths)
{
    private const string Project8Ps3 = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
    private const string ProvingGroundPs3 = "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)";
    private const string Project8Xen = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
    private const string ProvingGroundXen = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";

    [Theory]
    [InlineData("return-true")]
    [InlineData("return-false")]
    [InlineData("throw")]
    public void CancellationDuringTranscode_EscapesAndPreservesExistingDestination(string outcome)
    {
        using var temp = new CompressedAudioCancellationDirectory();
        var source = BuildMp3();
        CompressedAudioCancellationTests.AssertTranscoderCancellation(temp.Path, outcome,
            (transcoder, token) => LatePlatformAudio.ConvertToWav(
                source, "voice.wav.ps3", "converted", temp.Path, transcoder, token));
        Assert.Equal(BuildMp3(), source);
    }

    [Fact]
    public void Probe_StrictRawMp3ReportsAuthoredLayoutAndTimeline()
    {
        var data = BuildMp3(3, 3);
        var probe = LatePlatformAudio.Probe("voice.wav.ps3", data, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.Equal(LatePlatformAudioKind.Ps3MpegLayer3, probe.Kind);
        Assert.Equal(44_100, probe.SampleRate);
        Assert.Equal(1, probe.Channels);
        Assert.Equal(3, probe.FrameOrPacketCount);
        Assert.Equal(3456, probe.TimelineSampleCount);
        Assert.Equal(3456d / 44_100d, probe.DurationSeconds!.Value, 12);
        Assert.Equal(probe.DurationSeconds, AudioDurationProbe.Probe("PS3 MP3", data));

        Assert.Null(LatePlatformAudio.Probe("voice.mp3", data, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(LatePlatformAudio.Probe("voice.wav.ps3", [.. data, 0], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(LatePlatformAudio.Probe("voice.wav.ps3", data[..(data.Length / 3 * 2)], cancellationToken: TestContext.Current.CancellationToken));

        var id3 = new byte[data.Length + 10];
        "ID3"u8.CopyTo(id3);
        data.CopyTo(id3.AsSpan(10));
        Assert.Null(LatePlatformAudio.Probe("voice.wav.ps3", id3, cancellationToken: TestContext.Current.CancellationToken));

        var changedLayout = (byte[])data.Clone();
        var secondFrame = GetMpegFrameLength();
        changedLayout[secondFrame + 3] &= 0x3f;
        Assert.Null(LatePlatformAudio.Probe("voice.wav.ps3", changedLayout, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Probe_StrictXma1ValidatesRiffPacketsAndSeekTable()
    {
        var data = BuildXma(48_000, 2, 2);
        var probe = LatePlatformAudio.Probe("effect.wav.xen", data, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.Equal(LatePlatformAudioKind.Xbox360Xma1, probe.Kind);
        Assert.Equal(48_000, probe.SampleRate);
        Assert.Equal(2, probe.Channels);
        Assert.Equal(2, probe.FrameOrPacketCount);
        Assert.Null(probe.DurationSeconds);
        Assert.Null(AudioDurationProbe.Probe("XMA1", data));

        static void Reject(byte[] bytes)
        {
            Assert.Null(LatePlatformAudio.Probe("effect.wav.xen", bytes));
        }

        var malformed = (byte[])data.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(malformed.AsSpan(20), 1);
        Reject(malformed);

        malformed = (byte[])data.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(56), 2049);
        Reject(malformed);

        malformed = (byte[])data.Clone();
        malformed[60 + 3] = 1;
        Reject(malformed);

        malformed = (byte[])data.Clone();
        var seekOffset = 60 + 4096;
        BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(seekOffset + 20), 513);
        Reject(malformed);

        Reject(data[..^1]);
        Assert.Null(LatePlatformAudio.Probe("effect.wav.ps3", data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Probe_StrictSingleSampleFsb3DistinguishesMp3AndImaAdpcm()
    {
        var mp3 = LatePlatformAudio.Probe("voice.wav.ps3", BuildPs3FsbMp3(), TestContext.Current.CancellationToken);
        Assert.NotNull(mp3);
        Assert.Equal(LatePlatformAudioKind.Ps3Fsb3, mp3.Kind);
        Assert.Equal("MPEG Layer III", mp3.CodecName);
        Assert.Equal(44_100, mp3.SampleRate);
        Assert.Equal(1, mp3.Channels);

        var imaData = BuildPs3FsbIma();
        var ima = LatePlatformAudio.Probe("effect.wav.ps3", imaData, TestContext.Current.CancellationToken);
        Assert.NotNull(ima);
        Assert.Equal("IMA ADPCM", ima.CodecName);
        Assert.Equal(64d / 48_000d, ima.DurationSeconds!.Value, 12);
        Assert.Equal(ima.DurationSeconds, AudioDurationProbe.Probe("PS3 FSB3", imaData));

        imaData[24 + 80 + 2] = 89; // IMA step-table index is 0..88.
        Assert.Null(LatePlatformAudio.Probe("effect.wav.ps3", imaData, cancellationToken: TestContext.Current.CancellationToken));

        var mp3Data = BuildPs3FsbMp3();
        mp3Data[24 + 80] = 1; // The measured extended header tail is all zero.
        Assert.Null(LatePlatformAudio.Probe("voice.wav.ps3", mp3Data, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Routing_IsContentGatedAcrossProbeCliAndGui()
    {
        using var temp = new TempDirectory();
        var mp3 = Path.Combine(temp.Path, "voice.wav.PS3");
        var xma = Path.Combine(temp.Path, "effect.WAV.XEN");
        var foreignPs3 = Path.Combine(temp.Path, "foreign.wav.ps3");
        var foreignXen = Path.Combine(temp.Path, "foreign.wav.xen");
        File.WriteAllBytes(mp3, BuildMp3());
        File.WriteAllBytes(xma, BuildXma());
        File.WriteAllBytes(foreignPs3, "RIFF foreign"u8.ToArray());
        File.WriteAllBytes(foreignXen, "FSB3 foreign"u8.ToArray());

        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeAudio(mp3).Support);
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeAudio(xma).Support);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeAudio(foreignPs3).Support);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeAudio(foreignXen).Support);
        Assert.Equal(
            [mp3, xma],
            AudioCommand.SelectNamedCandidatePaths([mp3, xma, foreignPs3, foreignXen], cancellationToken: TestContext.Current.CancellationToken));

        Assert.NotNull(LatePlatformAudio.Probe("archive/voice.wav.ps3", BuildMp3(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(LatePlatformAudio.Probe(
            "archive/voice.wav.ps3", "foreign"u8.ToArray(), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ConvertToWav_StagesBytesAndPreservesDestinationOnFailure()
    {
        using var temp = new TempDirectory();
        var mp3 = BuildMp3();
        string? stagedInput = null;

        bool Succeed(string inputPath, string outputPath, out string error, CancellationToken cancellationToken)
        {
            stagedInput = inputPath;
            Assert.EndsWith(".mp3", inputPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(mp3, File.ReadAllBytes(inputPath));
            File.WriteAllBytes(outputPath, BuildWave(44_100, 1));
            error = "";
            return true;
        }

        var result = LatePlatformAudio.ConvertToWav(mp3, "voice.wav.ps3", "voice", temp.Path, Succeed, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(stagedInput);
        Assert.False(File.Exists(stagedInput));

        var destination = Path.Combine(temp.Path, "effect.wav");
        var original = BuildWave(48_000, 2);
        File.WriteAllBytes(destination, original);

        bool Fail(string inputPath, string outputPath, out string error, CancellationToken cancellationToken)
        {
            File.WriteAllBytes(outputPath, "partial"u8.ToArray());
            error = "decode failed";
            return false;
        }

        result = LatePlatformAudio.ConvertToWav(BuildXma(), "effect.wav.xen", "effect", temp.Path, Fail, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal("decode failed", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Equal(2, Directory.GetFiles(temp.Path).Length);

        bool DecodeFsb(string inputPath, string outputPath, out string error, CancellationToken cancellationToken)
        {
            Assert.EndsWith(".fsb", inputPath, StringComparison.OrdinalIgnoreCase);
            File.WriteAllBytes(outputPath, BuildWave(48_000, 1));
            error = "";
            return true;
        }

        result = LatePlatformAudio.ConvertToWav(BuildPs3FsbIma(), "effect.wav.ps3", "bank", temp.Path, DecodeFsb, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public void OutputStemPlanner_RemovesTheCompoundPlatformSuffixAndStillDisambiguates()
    {
        var stems = AudioOutputStemPlanner.Plan(
        [
            new AudioOutputStemInput("voice.wav.ps3", "a/voice.wav.ps3"),
            new AudioOutputStemInput("voice.wav.xen", "b/voice.wav.xen")
        ]);

        Assert.Equal(2, stems.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(stems, static stem => Assert.StartsWith("voice_", stem));
        Assert.DoesNotContain(stems, static stem => stem.Contains(".wav", StringComparison.OrdinalIgnoreCase));
    }

    [CorpusFact]
    public void Corpus_All6534CompoundFilesAreExactlyClassified()
    {
        var ps3 = new[] { Project8Ps3, ProvingGroundPs3 }
            .SelectMany(build => paths.FindSampleFiles(build, "*.wav.ps3"))
            .ToArray();
        var xen = new[] { Project8Xen, ProvingGroundXen }
            .SelectMany(build => paths.FindSampleFiles(build, "*.wav.xen"))
            .ToArray();
        Assert.Equal(3759, ps3.Length);
        Assert.Equal(2775, xen.Length);
        Assert.Equal(65_231_394L, ps3.Concat(xen).Sum(static path => new FileInfo(path).Length));

        var probes = ps3.Concat(xen).Select(path =>
        {
            var probe = LatePlatformAudio.Probe(path);
            Assert.True(probe != null, path);
            return probe;
        }).ToArray();
        Assert.Equal(6534, probes.Length);
        Assert.Equal(3530, probes.Count(static p => p.Kind == LatePlatformAudioKind.Ps3MpegLayer3));
        Assert.Equal(229, probes.Count(static p => p.Kind == LatePlatformAudioKind.Ps3Fsb3));
        Assert.Equal(2775, probes.Count(static p => p.Kind == LatePlatformAudioKind.Xbox360Xma1));
        var mp3 = probes.Where(static p => p.Kind == LatePlatformAudioKind.Ps3MpegLayer3).ToArray();
        Assert.Equal(117_786, mp3.Sum(static p => p.FrameOrPacketCount));
        Assert.Equal(121_280_832L, mp3.Sum(static p => p.TimelineSampleCount!.Value));
        Assert.Equal(3070, mp3.Count(static p => p.Channels == 1));
        Assert.Equal(460, mp3.Count(static p => p.Channels == 2));
        AssertRateCounts(mp3, (48_000, 2121), (32_000, 558), (44_100, 388),
            (24_000, 368), (22_050, 95));

        var fsb = probes.Where(static p => p.Kind == LatePlatformAudioKind.Ps3Fsb3).ToArray();
        Assert.Equal(160, fsb.Count(static p => p.CodecName == "MPEG Layer III"));
        Assert.Equal(69, fsb.Count(static p => p.CodecName == "IMA ADPCM"));
        Assert.Equal(213, fsb.Count(static p => p.Channels == 1));
        Assert.Equal(16, fsb.Count(static p => p.Channels == 2));
        AssertRateCounts(fsb, (48_000, 178), (44_100, 34), (24_000, 14), (22_050, 3));

        var xma = probes.Where(static p => p.Kind == LatePlatformAudioKind.Xbox360Xma1).ToArray();
        Assert.Equal(14_807, xma.Sum(static p => p.FrameOrPacketCount));
        Assert.Equal(2415, xma.Count(static p => p.Channels == 1));
        Assert.Equal(360, xma.Count(static p => p.Channels == 2));
        Assert.Equal(2618, xma.Count(static p => p.LoopCount == 0));
        Assert.Equal(157, xma.Count(static p => p.LoopCount == 255));
        AssertRateCounts(xma, (48_000, 2207), (44_100, 566), (22_050, 2));
    }

    [CorpusFact]
    public void Corpus_EachLateSingleStreamLayoutDecodesWithFfmpeg()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg() == null, "ffmpeg is not installed");
        var files = new[] { Project8Ps3, ProvingGroundPs3 }
            .SelectMany(build => paths.FindSampleFiles(build, "*.wav.ps3"))
            .Concat(new[] { Project8Xen, ProvingGroundXen }
                .SelectMany(build => paths.FindSampleFiles(build, "*.wav.xen")))
            .Select(path => (Path: path, Probe: LatePlatformAudio.Probe(path)))
            .Where(static item => item.Probe != null)
            .GroupBy(static item => (
                item.Probe!.Kind,
                item.Probe.CodecName,
                item.Probe.SampleRate,
                item.Probe.Channels,
                item.Probe.LoopCount))
            .Select(static group => group.MinBy(item => new FileInfo(item.Path).Length))
            .ToArray();
        Assert.Equal(27, files.Length);

        using var temp = new TempDirectory();
        for (var index = 0; index < files.Length; index++)
        {
            var result = LatePlatformAudio.ConvertToWav(
                files[index].Path, $"layout-{index}", temp.Path);
            Assert.True(result.Success, result.ErrorMessage);
        }
    }

    private static void AssertRateCounts(
        IEnumerable<LatePlatformAudioProbeResult> probes,
        params (int Rate, int Count)[] expected)
    {
        var actual = probes.GroupBy(static p => p.SampleRate!.Value)
            .ToDictionary(static group => group.Key, static group => group.Count());
        Assert.Equal(expected.Length, actual.Count);
        foreach (var (rate, count) in expected)
        {
            Assert.Equal(count, actual[rate]);
        }
    }

    /// <summary>Builds complete synthetic MPEG-1 Layer III frames with independently known 1,152-sample timelines.</summary>
    /// <param name="frameCount">The number of complete 417-byte frames.</param>
    /// <param name="channelMode">The header's channel mode; three is mono.</param>
    /// <returns>Strict synthetic frame bytes without tags or padding.</returns>
    internal static byte[] BuildMp3(int frameCount = 3, int channelMode = 3)
    {
        const uint baseHeader = 0xfffb9000; // MPEG-1 Layer III, 128 kbps, 44.1 kHz
        var header = baseHeader | ((uint)channelMode << 6);
        var frameLength = 144 * 128_000 / 44_100;
        var data = new byte[frameCount * frameLength];
        for (var frame = 0; frame < frameCount; frame++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(frame * frameLength), header);
        }

        return data;
    }

    private static int GetMpegFrameLength()
    {
        return 144 * 128_000 / 44_100;
    }

    /// <summary>Builds the exact synthetic legacy RIFF/XMA1 layout with 2,048-byte packets and cumulative seek words.</summary>
    /// <param name="sampleRate">The authored rate.</param>
    /// <param name="channels">The authored channel count.</param>
    /// <param name="packetCount">The number of complete packets.</param>
    /// <returns>The complete RIFF fixture with an intentionally unavailable terminal sample count.</returns>
    internal static byte[] BuildXma(int sampleRate = 48_000, int channels = 2, int packetCount = 2)
    {
        var encodedSize = packetCount * 2048;
        var seekSize = (packetCount + 2) * sizeof(uint);
        var data = new byte[60 + encodedSize + 8 + seekSize];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        "WAVEfmt "u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 0x0165);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 0x10d6);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 1);
        data[31] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 12_000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), (uint)sampleRate);
        data[49] = (byte)channels;
        "data"u8.CopyTo(data.AsSpan(52));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), (uint)encodedSize);

        var seekOffset = 60 + encodedSize;
        "seek"u8.CopyTo(data.AsSpan(seekOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(seekOffset + 4), (uint)seekSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(seekOffset + 8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(seekOffset + 12), (uint)packetCount);
        for (var packet = 0; packet < packetCount; packet++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                data.AsSpan(seekOffset + 16 + packet * 4), (uint)(packet * 512));
        }

        return data;
    }

    /// <summary>Builds a single-sample FSB3 MPEG bank with its exact 88-byte header and zero alignment tail.</summary>
    /// <param name="frameCount">The number of complete mono MPEG frames.</param>
    /// <returns>A bank whose authored sample count is 1,152 times its frame count.</returns>
    internal static byte[] BuildPs3FsbMp3(int frameCount = 3)
    {
        var payload = BuildMp3(frameCount);
        var encodedSize = (payload.Length + 15) & ~15;
        var data = BuildPs3FsbHeader(
            88,
            frameCount * 1152,
            encodedSize,
            44_100,
            1,
            0x00000220);
        payload.CopyTo(data.AsSpan(24 + 88));
        return data;
    }

    /// <summary>Builds a single-sample FSB3 IMA bank with valid per-channel zero state.</summary>
    /// <param name="blockCount">The number of 64-sample blocks.</param>
    /// <param name="channels">The mono or stereo channel count.</param>
    /// <returns>A bank with 36 encoded bytes per channel per block.</returns>
    internal static byte[] BuildPs3FsbIma(int blockCount = 1, ushort channels = 1)
    {
        var encodedSize = 36 * channels * blockCount;
        return BuildPs3FsbHeader(
            80,
            64 * blockCount,
            encodedSize,
            48_000,
            channels,
            channels == 2 ? 0x00400040u : 0x00400020u);
    }

    private static byte[] BuildPs3FsbHeader(
        int headerSize,
        int decodedSamples,
        int encodedSize,
        int sampleRate,
        ushort channels,
        uint mode)
    {
        var data = new byte[24 + headerSize + encodedSize];
        "FSB3"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), (uint)encodedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0x00030001);

        var header = data.AsSpan(24, headerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header, 80);
        "sample.wav"u8.CopyTo(header[2..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[32..], (uint)decodedSamples);
        BinaryPrimitives.WriteUInt32LittleEndian(header[36..], (uint)encodedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[44..], (uint)(decodedSamples - 1));
        BinaryPrimitives.WriteUInt32LittleEndian(header[48..], mode);
        BinaryPrimitives.WriteInt32LittleEndian(header[52..], sampleRate);
        BinaryPrimitives.WriteUInt16LittleEndian(header[56..], 255);
        BinaryPrimitives.WriteInt16LittleEndian(header[58..], 128);
        BinaryPrimitives.WriteUInt16LittleEndian(header[60..], 255);
        BinaryPrimitives.WriteUInt16LittleEndian(header[62..], channels);
        BinaryPrimitives.WriteSingleLittleEndian(header[64..], 1f);
        BinaryPrimitives.WriteSingleLittleEndian(header[68..], 10_000f);
        return data;
    }

    private static byte[] BuildWave(int sampleRate, int channels)
    {
        const int frames = 32;
        var dataBytes = frames * channels * sizeof(short);
        var data = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        "WAVEfmt "u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), (uint)(sampleRate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 16);
        "data"u8.CopyTo(data.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), (uint)dataBytes);
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly CompressedAudioCancellationDirectory _owned = new();

        public string Path => _owned.Path;

        public void Dispose()
        {
            _owned.Dispose();
        }
    }
}

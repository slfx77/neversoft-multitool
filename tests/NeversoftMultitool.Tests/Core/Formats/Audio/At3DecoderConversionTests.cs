using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class At3DecoderConversionTests(TestPaths paths)
{
    private static readonly int[] SupportedChannelCounts = [1, 2];

    private const string RemixBuild = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Project8FinalBuild = "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";
    private const string Project8Rev1Build = "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)";

    private const string Project8Mono =
        "PSP_GAME/USRDIR/Streams/streamsp/streams/at3/peds/ped_skateclub_01/ped_skateclub_01_bumps_09.at3";

    private const string Project8Stereo =
        "PSP_GAME/USRDIR/Streams/streamsp/streams/at3/vo/crowds/cheer_small_03.at3";

    [Theory]
    [InlineData("return-true", false)]
    [InlineData("return-false", false)]
    [InlineData("throw", false)]
    [InlineData("return-true", true)]
    [InlineData("return-false", true)]
    [InlineData("throw", true)]
    public void CancellationDuringTranscode_EscapesBothNativeWindowAndFallbackAdapters(string outcome, bool native)
    {
        foreach (var pathBacked in new[] { false, true })
        {
            using var temp = new CompressedAudioCancellationDirectory();
            var source = native ? BuildNativeAt3(1, 4096, 2192) : BuildAt3();
            var sourcePath = Path.Combine(temp.Path, "source.at3");
            if (pathBacked)
            {
                File.WriteAllBytes(sourcePath, source);
            }

            CompressedAudioCancellationTests.AssertTranscoderCancellation(temp.Path, outcome,
                (transcoder, token) => pathBacked
                    ? At3Decoder.ConvertToWav(sourcePath, "converted", temp.Path, transcoder, token)
                    : At3Decoder.ConvertToWav(source, "converted", temp.Path, transcoder, token));
            if (pathBacked)
            {
                Assert.Equal(source, File.ReadAllBytes(sourcePath));
            }
        }
    }

    [Theory]
    [InlineData("failure-partial")]
    [InlineData("failure-valid-wave")]
    [InlineData("missing-output")]
    [InlineData("empty-output")]
    [InlineData("malformed-output")]
    [InlineData("wrong-rate")]
    [InlineData("wrong-channels")]
    [InlineData("truncated-output")]
    [InlineData("throw-after-write")]
    public void ConversionFailure_PreservesSourceAndExistingPlayableDestination(string outcome)
    {
        foreach (var archiveBacked in new[] { false, true })
        {
            using var temp = new TempDirectory(paths);
            var source = BuildAt3();
            var inputPath = Path.Combine(temp.Path, "source.at3");
            File.WriteAllBytes(inputPath, source);
            var destination = Path.Combine(temp.Path, "converted.wav");
            var sentinel = BuildWave(32_000, 2);
            File.WriteAllBytes(destination, sentinel);
            string? stagedInput = null;
            string? stagedOutput = null;

            bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
            {
                stagedInput = input;
                stagedOutput = output;
                Assert.Equal(source, File.ReadAllBytes(input));
                Assert.NotEqual(destination, output);
                Assert.Equal(temp.Path, Path.GetDirectoryName(output));
                Assert.Equal(sentinel, File.ReadAllBytes(destination));
                switch (outcome)
                {
                    case "failure-partial":
                    case "throw-after-write":
                        File.WriteAllBytes(output, "partial decoder output"u8.ToArray());
                        break;
                    case "failure-valid-wave":
                        File.WriteAllBytes(output, BuildWave(44_100, 1));
                        break;
                    case "empty-output":
                        File.WriteAllBytes(output, []);
                        break;
                    case "malformed-output":
                        File.WriteAllBytes(output, new byte[256]);
                        break;
                    case "wrong-rate":
                        File.WriteAllBytes(output, BuildWave(48_000, 1));
                        break;
                    case "wrong-channels":
                        File.WriteAllBytes(output, BuildWave(44_100, 2));
                        break;
                    case "truncated-output":
                        File.WriteAllBytes(output, BuildWave(44_100, 1)[..^2]);
                        break;
                }

                if (outcome == "throw-after-write")
                {
                    throw new IOException("sentinel decoder exception");
                }

                error = "sentinel decoder failure";
                return !outcome.StartsWith("failure", StringComparison.Ordinal);
            }

            var result = archiveBacked
                ? At3Decoder.ConvertToWav(source, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken) : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);

            Assert.False(result.Success);
            Assert.False(result.Skipped);
            Assert.Equal(0, result.SamplesWritten);
            // The bridge catches transcoder exceptions, including a failed
            // assertion inside the callback. Pin its actual failure reason so
            // a broken staging precondition cannot masquerade as this case.
            var expectedError = outcome switch
            {
                "failure-partial" or "failure-valid-wave" => "sentinel decoder failure",
                "throw-after-write" => "sentinel decoder exception",
                _ => "ffmpeg produced no playable PCM16 WAV with the authored ATRAC audio layout"
            };
            Assert.Equal(expectedError, result.ErrorMessage);
            Assert.Equal(sentinel, File.ReadAllBytes(destination));
            Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 32_000, 2, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(source, File.ReadAllBytes(inputPath));
            Assert.Equal(BuildAt3(), source);
            Assert.NotNull(stagedOutput);
            Assert.False(File.Exists(stagedOutput));
            Assert.NotNull(stagedInput);
            Assert.Equal(!archiveBacked, File.Exists(stagedInput));
            Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
        }
    }

    [Theory]
    [InlineData(0xFFFE, 44_100, 1)]
    [InlineData(0xFFFE, 44_100, 2)]
    [InlineData(0x0270, 32_000, 1)]
    [InlineData(0x1234, 22_050, 3)]
    public void ConversionSuccess_UsesAuthoredLayoutWithoutACodecAllowlist(
        int formatTag, int sampleRate, int channels)
    {
        foreach (var archiveBacked in new[] { false, true })
        {
            using var temp = new TempDirectory(paths);
            var source = BuildAt3(formatTag, sampleRate, channels);
            var inputPath = Path.Combine(temp.Path, "source.at3");
            File.WriteAllBytes(inputPath, source);
            var destination = Path.Combine(temp.Path, "converted.wav");
            var sentinel = BuildWave(8_000, 1);
            var decoded = BuildWave(sampleRate, channels);
            File.WriteAllBytes(destination, sentinel);
            string? stagedInput = null;
            string? stagedOutput = null;

            bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
            {
                stagedInput = input;
                stagedOutput = output;
                Assert.EndsWith(".at3", input, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(source, File.ReadAllBytes(input));
                Assert.Equal(sentinel, File.ReadAllBytes(destination));
                Assert.NotEqual(destination, output);
                File.WriteAllBytes(output, decoded);
                error = "";
                return true;
            }

            var result = archiveBacked
                ? At3Decoder.ConvertToWav(source, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken) : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(result.Skipped);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(decoded, File.ReadAllBytes(destination));
            Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, sampleRate, channels, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(source, File.ReadAllBytes(inputPath));
            Assert.Equal(BuildAt3(formatTag, sampleRate, channels), source);
            Assert.NotNull(stagedInput);
            Assert.Equal(!archiveBacked, File.Exists(stagedInput));
            Assert.NotNull(stagedOutput);
            Assert.False(File.Exists(stagedOutput));
            Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
        }
    }

    [Theory]
    [InlineData("missing-format")]
    [InlineData("truncated-format")]
    [InlineData("missing-data")]
    [InlineData("empty-data")]
    [InlineData("zero-rate")]
    [InlineData("overflowed-rate")]
    [InlineData("zero-channels")]
    public void MalformedAuthoredLayout_FailsBeforeTranscodingOrCreatingOutput(string defect)
    {
        using var temp = new TempDirectory(paths);
        var source = BuildAt3();
        switch (defect)
        {
            case "missing-format":
                "JUNK"u8.CopyTo(source.AsSpan(12));
                break;
            case "truncated-format":
                source = source[..35];
                break;
            case "missing-data":
                "JUNK"u8.CopyTo(source.AsSpan(88));
                break;
            case "empty-data":
                BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(92), 0);
                break;
            case "zero-rate":
                BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(24), 0);
                break;
            case "overflowed-rate":
                BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(24), uint.MaxValue);
                break;
            case "zero-channels":
                BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(22), 0);
                break;
        }

        var inputPath = Path.Combine(temp.Path, "source.at3");
        var outputDirectory = Path.Combine(temp.Path, "not-created");
        File.WriteAllBytes(inputPath, source);
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            error = "must not be invoked";
            return true;
        }

        var pathResult = At3Decoder.ConvertToWav(inputPath, "converted", outputDirectory, Transcode, TestContext.Current.CancellationToken);
        var bytesResult = At3Decoder.ConvertToWav(source, "converted", outputDirectory, Transcode, TestContext.Current.CancellationToken);
        foreach (var result in new[] { pathResult, bytesResult })
        {
            Assert.False(result.Success);
            Assert.False(result.Skipped);
            Assert.Contains("authored", result.ErrorMessage);
        }

        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Equal(source, File.ReadAllBytes(inputPath));
    }

    [Fact]
    public void PathConversion_RejectsCanonicalSourceDestinationAliasBeforeTranscoding()
    {
        using var temp = new TempDirectory(paths);
        var source = BuildAt3();
        var inputPath = Path.Combine(temp.Path, "source.wav");
        File.WriteAllBytes(inputPath, source);
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            File.WriteAllBytes(output, BuildWave(44_100, 1));
            error = "";
            return true;
        }

        var aliases = new List<(string Stem, string Directory)>
        {
            ("source", temp.Path),
            ("source", Path.Combine(temp.Path, "unused", ".."))
        };
        if (OperatingSystem.IsWindows())
        {
            aliases.Add(("SOURCE", temp.Path.ToUpperInvariant()));
        }

        foreach (var alias in aliases)
        {
            var result = At3Decoder.ConvertToWav(inputPath, alias.Stem, alias.Directory, Transcode, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Contains("source input", result.ErrorMessage);
            Assert.Equal(source, File.ReadAllBytes(inputPath));
        }

        // The ordinary public overload derives the same stem and must reject
        // the alias without needing ffmpeg to be installed.
        var publicResult = At3Decoder.ConvertToWav(inputPath, temp.Path, TestContext.Current.CancellationToken);
        Assert.False(publicResult.Success);
        Assert.Contains("source input", publicResult.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(source, File.ReadAllBytes(inputPath));
        Assert.Single(Directory.GetFiles(temp.Path));
        Assert.Empty(Directory.GetDirectories(temp.Path));
    }

    [Fact]
    public void PathConversion_NonRiffInputIsSkippedWithoutInvokingTranscoder()
    {
        using var temp = new TempDirectory(paths);
        var inputPath = Path.Combine(temp.Path, "foreign.at3");
        var source = new byte[64];
        File.WriteAllBytes(inputPath, source);
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            error = "must not be invoked";
            return false;
        }

        var result = At3Decoder.ConvertToWav(inputPath, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);
        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal(0, calls);
        Assert.Equal(source, File.ReadAllBytes(inputPath));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void OutputStem_CannotEscapeTheChosenDirectory()
    {
        using var temp = new TempDirectory(paths);
        var source = BuildAt3();
        var outputDirectory = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(outputDirectory);
        var destination = Path.Combine(temp.Path, "escape.wav");
        var sentinel = BuildWave(8_000, 1);
        File.WriteAllBytes(destination, sentinel);
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            error = "must not be invoked";
            return false;
        }

        var result = At3Decoder.ConvertToWav(source, "../escape", outputDirectory, Transcode, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Contains("stem", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(sentinel, File.ReadAllBytes(destination));
        Assert.Empty(Directory.GetFiles(outputDirectory));
    }

    [Theory]
    [InlineData(1, 2048, 6410, false, 0)]
    [InlineData(2, 2048, 6880, false, 0)]
    [InlineData(1, 2588, 4097, true, 0)]
    [InlineData(2, 3151, 4097, true, 7)]
    public void NativePlaybackWindow_CropsExactRawSamplesAndPreservesAuthoredLoopMetadata(
        int channels, uint delay, uint frameCount, bool hasLoop, uint playCount)
    {
        foreach (var archiveBacked in new[] { false, true })
        {
            using var temp = new TempDirectory(paths);
            Pcm16WavLoop? loop = hasLoop ? new Pcm16WavLoop(11, frameCount - 13, playCount) : null;
            var source = BuildNativeAt3(channels, frameCount, delay, loop);
            var unchanged = source.ToArray();
            var inputPath = Path.Combine(temp.Path, "source.at3");
            File.WriteAllBytes(inputPath, source);
            using var input = new MemoryStream(source, false);
            var window = At3RiffPlaybackWindow.Read(input, TestContext.Current.CancellationToken);
            Assert.NotNull(window);
            Assert.Equal(delay + 368L, window.FirstValidSample);
            Assert.Equal(frameCount, window.FactSampleCount);
            Assert.Equal(delay, window.FactFirstSampleOffset);
            Assert.Equal(loop, window.Loop);
            Assert.Equal(frameCount / 44_100d, AudioDurationProbe.Probe("AT3", source));

            var raw = BuildRampWave(channels, checked((int)window.EncodedSampleCapacity));
            Assert.True(RiffWaveReader.TryRead(raw, out var rawWave));
            var expected = raw.AsSpan(
                checked(rawWave.DataOffset + (int)window.FirstValidSample * channels * sizeof(short)),
                checked((int)frameCount * channels * sizeof(short))).ToArray();
            var destination = Path.Combine(temp.Path, "converted.wav");
            var sentinel = BuildWave(8_000, 1);
            File.WriteAllBytes(destination, sentinel);
            string? stagedOutput = null;
            string? stagedInput = null;

            bool Transcode(string original, string output, out string error, CancellationToken cancellationToken)
            {
                stagedInput = original;
                stagedOutput = output;
                Assert.Equal(source, File.ReadAllBytes(original));
                Assert.Equal(sentinel, File.ReadAllBytes(destination));
                File.WriteAllBytes(output, raw);
                error = "";
                return true;
            }

            var result = archiveBacked
                ? At3Decoder.ConvertToWav(source, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken) : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            var converted = File.ReadAllBytes(destination);
            Assert.True(RiffWaveReader.TryRead(converted, out var wave));
            Assert.Equal(expected, converted.AsSpan(wave.DataOffset, wave.DataLength).ToArray());
            Assert.Equal(loop, ReadWaveLoop(converted));
            Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 44_100, channels, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(unchanged, source);
            Assert.Equal(unchanged, File.ReadAllBytes(inputPath));
            Assert.NotNull(stagedOutput);
            Assert.False(File.Exists(stagedOutput));
            Assert.NotNull(stagedInput);
            Assert.Equal(!archiveBacked, File.Exists(stagedInput));
            Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
        }
    }

    [Fact]
    public void NativePlaybackWindow_LargePreDataMetadataHasIdenticalPathAndByteArrayConversion()
    {
        using var temp = new TempDirectory(paths);
        const int channels = 2;
        const uint frames = 6880;
        const uint delay = 2048;
        var loop = new Pcm16WavLoop(11, frames - 13, 3);
        var junk = new byte[8 + RiffWaveReader.HeaderProbeBytes + 12];
        "JUNK"u8.CopyTo(junk);
        WriteUInt32(junk, 4, (uint)(junk.Length - 8));
        var source = InsertChunk(BuildNativeAt3(channels, frames, delay, loop), 12, junk);
        var unchanged = source.ToArray();
        Assert.False(RiffWaveReader.TryRead(source.AsSpan(0, RiffWaveReader.HeaderProbeBytes), out _));
        using var input = new MemoryStream(source, false);
        var window = At3RiffPlaybackWindow.Read(input, TestContext.Current.CancellationToken);
        Assert.NotNull(window);
        Assert.Equal(frames / 44_100d, AudioDurationProbe.Probe("AT3", source));
        var inputPath = Path.Combine(temp.Path, "source.at3");
        File.WriteAllBytes(inputPath, source);
        var raw = BuildRampWave(channels, checked((int)window.EncodedSampleCapacity));
        Assert.True(RiffWaveReader.TryRead(raw, out var rawWave));
        var expected = raw.AsSpan(
            checked(rawWave.DataOffset + ((int)delay + 368) * channels * sizeof(short)),
            checked((int)frames * channels * sizeof(short))).ToArray();
        var calls = 0;

        bool Transcode(string original, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            Assert.Equal(source, File.ReadAllBytes(original));
            File.WriteAllBytes(output, raw);
            error = "";
            return true;
        }

        var pathResult = At3Decoder.ConvertToWav(inputPath, "path", temp.Path, Transcode, TestContext.Current.CancellationToken);
        var bytesResult = At3Decoder.ConvertToWav(source, "bytes", temp.Path, Transcode, TestContext.Current.CancellationToken);
        Assert.True(pathResult.Success, pathResult.ErrorMessage);
        Assert.True(bytesResult.Success, bytesResult.ErrorMessage);
        Assert.Equal(2, calls);
        var pathOutput = File.ReadAllBytes(Path.Combine(temp.Path, "path.wav"));
        var bytesOutput = File.ReadAllBytes(Path.Combine(temp.Path, "bytes.wav"));
        Assert.Equal(pathOutput, bytesOutput);
        Assert.True(RiffWaveReader.TryRead(pathOutput, out var wave));
        Assert.Equal(expected, pathOutput.AsSpan(wave.DataOffset, wave.DataLength).ToArray());
        Assert.Equal(loop, ReadWaveLoop(pathOutput));
        Assert.Equal(unchanged, source);
        Assert.Equal(unchanged, File.ReadAllBytes(inputPath));
        Assert.Equal(3, Directory.GetFiles(temp.Path).Length);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("already-trimmed")]
    [InlineData("truncated-wave")]
    [InlineData("failed-decoder")]
    public void NativePlaybackWindow_RejectsUnexpectedDecoderLengthWithoutPublishing(string outcome)
    {
        foreach (var archiveBacked in new[] { false, true })
        {
            using var temp = new TempDirectory(paths);
            var source = BuildNativeAt3(2, 6410, 2048);
            var inputPath = Path.Combine(temp.Path, "source.at3");
            File.WriteAllBytes(inputPath, source);
            var destination = Path.Combine(temp.Path, "converted.wav");
            var sentinel = BuildWave(8_000, 1);
            File.WriteAllBytes(destination, sentinel);
            var frames = outcome switch
            {
                "short" => 10239,
                "long" => 10241,
                "already-trimmed" => 6410,
                _ => 10240
            };
            string? stagedOutput = null;
            string? stagedInput = null;

            bool Transcode(string original, string output, out string error, CancellationToken cancellationToken)
            {
                stagedInput = original;
                stagedOutput = output;
                var raw = BuildRampWave(2, frames);
                File.WriteAllBytes(output, outcome == "truncated-wave" ? raw[..^2] : raw);
                error = "sentinel compressed-frame failure";
                return outcome != "failed-decoder";
            }

            var result = archiveBacked
                ? At3Decoder.ConvertToWav(source, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken) : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            var expectedError = outcome switch
            {
                "failed-decoder" => "sentinel compressed-frame failure",
                "truncated-wave" => "ATRAC3+ decoder did not produce a complete authored-layout PCM16 WAV",
                _ => "ATRAC3+ decoder PCM frame count does not match the full encoded capacity"
            };
            Assert.Equal(expectedError, result.ErrorMessage);
            Assert.Equal(sentinel, File.ReadAllBytes(destination));
            Assert.Equal(source, File.ReadAllBytes(inputPath));
            Assert.NotNull(stagedOutput);
            Assert.False(File.Exists(stagedOutput));
            Assert.NotNull(stagedInput);
            Assert.Equal(!archiveBacked, File.Exists(stagedInput));
            Assert.Equal(2, Directory.GetFiles(temp.Path).Length);
        }
    }

    [Theory]
    [InlineData("riff-size")]
    [InlineData("fmt-size")]
    [InlineData("fmt-extension")]
    [InlineData("block-samples")]
    [InlineData("block-alignment")]
    [InlineData("fact-12")]
    [InlineData("missing-fact")]
    [InlineData("duplicate-fact")]
    [InlineData("duplicate-fmt")]
    [InlineData("zero-count")]
    [InlineData("zero-delay")]
    [InlineData("window-overrun")]
    [InlineData("whole-block-padding")]
    [InlineData("unaligned-data")]
    [InlineData("truncated-data")]
    [InlineData("post-data-chunk")]
    [InlineData("post-data-loop")]
    [InlineData("loop-cue")]
    [InlineData("loop-type")]
    [InlineData("loop-fraction")]
    [InlineData("loop-before-window")]
    [InlineData("loop-after-window")]
    public void NativePlaybackWindow_MalformedRecognizedProfileFailsBeforeTranscoding(string defect)
    {
        using var temp = new TempDirectory(paths);
        var source = BuildNativeAt3(1, 6410, 2048, new Pcm16WavLoop(0, 6409, 0));
        switch (defect)
        {
            case "riff-size": WriteUInt32(source, 4, 12); break;
            case "fmt-size": WriteUInt32(source, 16, 51); break;
            case "fmt-extension": BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(36), 33); break;
            case "block-samples": BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(38), 1024); break;
            case "block-alignment": BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(32), 0); break;
            case "fact-12": WriteUInt32(source, 76, 12); break;
            case "missing-fact": "JUNK"u8.CopyTo(source.AsSpan(72)); break;
            case "duplicate-fact": source = InsertChunk(source, 88, source.AsSpan(72, 16).ToArray()); break;
            case "duplicate-fmt": source = InsertChunk(source, 72, source.AsSpan(12, 60).ToArray()); break;
            case "zero-count": WriteUInt32(source, 80, 0); break;
            case "zero-delay": WriteUInt32(source, 84, 0); break;
            case "window-overrun": WriteUInt32(source, 80, uint.MaxValue); break;
            case "whole-block-padding": WriteUInt32(source, 80, 1); break;
            case "unaligned-data": WriteUInt32(source, 160, 3719); break;
            case "truncated-data": source = source[..^1]; break;
            case "post-data-chunk": source = InsertChunk(source, source.Length, "JUNK\0\0\0\0"u8.ToArray()); break;
            case "post-data-loop":
                var withoutLoop = BuildNativeAt3(1, 6410, 2048);
                source = InsertChunk(withoutLoop, withoutLoop.Length, source.AsSpan(88, 68).ToArray());
                break;
            case "loop-cue": WriteUInt32(source, 132, 1); break;
            case "loop-type": WriteUInt32(source, 136, 1); break;
            case "loop-fraction": WriteUInt32(source, 148, 1); break;
            case "loop-before-window": WriteUInt32(source, 140, 2047); break;
            case "loop-after-window": WriteUInt32(source, 144, 2048 + 6410); break;
        }

        using (var stream = new MemoryStream(source, false))
        {
            Assert.Throws<InvalidDataException>(() => At3RiffPlaybackWindow.Read(stream, TestContext.Current.CancellationToken));
        }

        Assert.Null(AudioDurationProbe.Probe("AT3", source));
        var inputPath = Path.Combine(temp.Path, "source.at3");
        File.WriteAllBytes(inputPath, source);
        var outputDirectory = Path.Combine(temp.Path, "not-created");
        var calls = 0;

        bool Transcode(string original, string output, out string error, CancellationToken cancellationToken)
        {
            calls++;
            error = "must not run";
            return false;
        }

        foreach (var result in new[]
                 {
                     At3Decoder.ConvertToWav(inputPath, "converted", outputDirectory, Transcode, TestContext.Current.CancellationToken),
                     At3Decoder.ConvertToWav(source, "converted", outputDirectory, Transcode, TestContext.Current.CancellationToken)
        })
        {
            Assert.False(result.Success);
            Assert.False(result.Skipped);
        }

        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Equal(source, File.ReadAllBytes(inputPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativePlaybackWindow_OtherGuidOrCodecRetainsTheGenericConversion(bool differentTag)
    {
        using var temp = new TempDirectory(paths);
        var source = BuildNativeAt3(1, 6410, 2048);
        if (differentTag)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(20), 0x0270);
        }
        else
        {
            source[44] ^= 1;
        }

        using var input = new MemoryStream(source, false);
        Assert.Null(At3RiffPlaybackWindow.Read(input, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(AudioDurationProbe.Probe("AT3", source));
        var genericDecoded = BuildWave(44_100, 1);

        bool Transcode(string original, string output, out string error, CancellationToken cancellationToken)
        {
            File.WriteAllBytes(output, genericDecoded);
            error = "";
            return true;
        }

        var result = At3Decoder.ConvertToWav(source, "converted", temp.Path, Transcode, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(genericDecoded, File.ReadAllBytes(Path.Combine(temp.Path, "converted.wav")));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(152)]
    [InlineData(744)]
    public void NativePlaybackWindow_UsesTheAuthoredEncodedBlockAlignment(ushort alignment)
    {
        var source = BuildNativeAt3(1, 6410, 2048, blockAlignment: alignment);
        using var input = new MemoryStream(source, false);
        var window = At3RiffPlaybackWindow.Read(input, TestContext.Current.CancellationToken);
        Assert.NotNull(window);
        Assert.Equal(alignment, window.EncodedBlockAlignment);
        Assert.Equal(10240, window.EncodedSampleCapacity);
    }

    [CorpusTheory]
    [InlineData(RemixBuild, 2744, 2556, 188, 1_342_139_513L, 1_351_559_168L)]
    [InlineData(Project8FinalBuild, 4689, 4534, 155, 1_305_856_968L, 1_321_953_280L)]
    [InlineData(Project8Rev1Build, 4689, 4534, 155, 1_305_856_968L, 1_321_953_280L)]
    public void Corpus_All12122At3FilesRetainAReadableAuthoredLayout(
        string build, int count, int monoCount, int stereoCount, long factFrames, long encodedFrames)
    {
        Assert.SkipUnless(paths.HasSampleBuilds, "Sample builds are not installed");
        // Include the three uppercase PSP_GAME/SND0.AT3 files on case-sensitive
        // filesystems as well as the lowercase in-game streams.
        var files = paths.FindSampleFiles(build, "*.at3")
            .Concat(paths.FindSampleFiles(build, "*.AT3"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(count, files.Length);
        var mono = 0;
        var stereo = 0;
        var samplerHeaders = 0;
        long actualFactFrames = 0, actualEncodedFrames = 0;
        foreach (var inputPath in files)
        {
            using var input = File.OpenRead(inputPath);
            var header = new byte[(int)Math.Min(input.Length, RiffWaveReader.HeaderProbeBytes)];
            input.ReadExactly(header);
            Assert.True(At3Decoder.IsAt3(header), inputPath);
            Assert.True(RiffWaveReader.TryRead(header, out var wave), inputPath);
            Assert.Equal(0xFFFE, wave.FormatTag);
            Assert.Equal(44_100, wave.SampleRate);
            Assert.Contains(wave.Channels, SupportedChannelCounts);
            Assert.True(wave.DataLength > 0, inputPath);
            var window = At3RiffPlaybackWindow.Read(input);
            Assert.NotNull(window);
            Assert.Equal(wave.SampleRate, window.SampleRate);
            Assert.Equal(wave.Channels, window.Channels);
            Assert.Equal(744, window.EncodedBlockAlignment);
            Assert.Equal((input.Length - wave.DataOffset) / 744 * 2048, window.EncodedSampleCapacity);
            Assert.InRange(window.EncodedSampleCapacity - window.FirstValidSample - window.FactSampleCount, 0L, 2047L);
            actualFactFrames += window.FactSampleCount;
            actualEncodedFrames += window.EncodedSampleCapacity;
            if (wave.DataOffset == 164)
            {
                Assert.Equal("SND0.AT3", Path.GetFileName(inputPath));
                Assert.Equal("smpl"u8.ToArray(), header.AsSpan(88, 4).ToArray());
                Assert.Equal(build == RemixBuild ? 2588u : 3151u, window.FactFirstSampleOffset);
                Assert.Equal(new Pcm16WavLoop(0, window.FactSampleCount - 1, 0), window.Loop);
                samplerHeaders++;
            }
            else
            {
                Assert.Equal(96, wave.DataOffset);
                Assert.Equal(2048u, window.FactFirstSampleOffset);
                Assert.Null(window.Loop);
            }

            Assert.Equal(52U, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)));
            Assert.Equal(input.Length - 8,
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
            Assert.Equal(input.Length - wave.DataOffset,
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(wave.DataOffset - 4)));
            if (wave.Channels == 1)
            {
                mono++;
            }
            else
            {
                stereo++;
            }
        }

        Assert.Equal(monoCount, mono);
        Assert.Equal(stereoCount, stereo);
        Assert.Equal(1, samplerHeaders);
        Assert.Equal(factFrames, actualFactFrames);
        Assert.Equal(encodedFrames, actualEncodedFrames);
    }

    [CorpusTheory]
    [InlineData(RemixBuild,
        "PSP_GAME/USRDIR/Streams/streamsp/streams/at3/se/sfx/sk6_se_robot_beep02.at3", 1, 6410, false)]
    [InlineData(RemixBuild,
        "PSP_GAME/USRDIR/Music/musicp/music/at3/cutscenes/levelevents/lv_le_sdrop.at3", 2, 188349, true)]
    [InlineData(Project8FinalBuild, Project8Mono, 1, 6880, false)]
    [InlineData(Project8FinalBuild, Project8Stereo, 2, 49392, true)]
    [InlineData(Project8Rev1Build, Project8Mono, 1, 6880, true)]
    [InlineData(Project8Rev1Build, Project8Stereo, 2, 49392, false)]
    public void Corpus_ThreeBuildMonoAndStereoFixturesConvertWithoutChangingSources(
        string build, string relativePath, int channels, int frames, bool archiveBacked)
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg() == null, "ffmpeg is not installed");
        Assert.SkipUnless(paths.HasSampleBuilds, "Sample builds are not installed");
        var inputPath = Path.Combine(paths.SampleBuildsDir!, build,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(inputPath), inputPath);
        var source = File.ReadAllBytes(inputPath);
        Assert.True(RiffWaveReader.TryRead(source, out var authored));
        Assert.Equal(44_100, authored.SampleRate);
        Assert.Equal(channels, authored.Channels);
        Assert.Equal("fact"u8.ToArray(), source.AsSpan(72, 4).ToArray());
        Assert.Equal((uint)frames, BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(80)));
        Assert.Equal(frames / 44_100d, AudioDurationProbe.Probe("AT3", source));

        using var temp = new TempDirectory(paths);
        var destination = Path.Combine(temp.Path, "converted.wav");
        File.WriteAllBytes(destination, BuildWave(8_000, 1));
        var result = archiveBacked
            ? At3Decoder.ConvertToWav(source, "converted", temp.Path)
            : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path);

        Assert.True(result.Success, $"{inputPath}: {result.ErrorMessage}");
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, authored.SampleRate, channels));
        Assert.True(RiffWaveReader.TryReadHeader(destination, out var decoded));
        Assert.Equal(frames * channels * sizeof(short), decoded.DataLength);
        Assert.Null(ReadWaveLoop(File.ReadAllBytes(destination)));
        Assert.Equal(source, File.ReadAllBytes(inputPath));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [CorpusTheory]
    [InlineData(RemixBuild, 744564, 2588, false)]
    [InlineData(Project8FinalBuild, 768577, 3151, true)]
    [InlineData(Project8Rev1Build, 768577, 3151, false)]
    public void Corpus_Snd0VariableDelayPreservesExactFramesAndForwardLoop(
        string build, uint frames, uint delay, bool archiveBacked)
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg() == null, "ffmpeg is not installed");
        Assert.SkipUnless(paths.HasSampleBuilds, "Sample builds are not installed");
        var inputPath = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "SND0.AT3");
        Assert.True(File.Exists(inputPath), inputPath);
        var source = File.ReadAllBytes(inputPath);
        using var input = new MemoryStream(source, false);
        var window = At3RiffPlaybackWindow.Read(input);
        Assert.NotNull(window);
        Assert.Equal(frames, window.FactSampleCount);
        Assert.Equal(delay, window.FactFirstSampleOffset);
        Assert.Equal(new Pcm16WavLoop(0, frames - 1, 0), window.Loop);
        Assert.Equal(frames / 44_100d, AudioDurationProbe.Probe("AT3", source));
        using var temp = new TempDirectory(paths);
        var destination = Path.Combine(temp.Path, "converted.wav");
        File.WriteAllBytes(destination, BuildWave(8_000, 1));
        var result = archiveBacked
            ? At3Decoder.ConvertToWav(source, "converted", temp.Path)
            : At3Decoder.ConvertToWav(inputPath, "converted", temp.Path);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 44_100, 2));
        var output = File.ReadAllBytes(destination);
        Assert.True(RiffWaveReader.TryRead(output, out var wave));
        Assert.Equal((long)frames * 2 * sizeof(short), wave.DataLength);
        Assert.Equal(window.Loop, ReadWaveLoop(output));
        Assert.Equal(source, File.ReadAllBytes(inputPath));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    private static byte[] BuildNativeAt3(
        int channels, uint frames, uint delay, Pcm16WavLoop? loop = null, ushort blockAlignment = 744)
    {
        var blockCount = ((long)frames + delay + 368 + 2047) / 2048;
        var dataOffset = loop == null ? 96 : 164;
        var dataBytes = checked((int)(blockCount * blockAlignment));
        var source = new byte[checked(dataOffset + dataBytes)];
        BuildAt3(channels: channels).AsSpan(0, 88).CopyTo(source);
        WriteUInt32(source, 4, checked((uint)(source.Length - 8)));
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(32), blockAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(38), 2048);
        WriteUInt32(source, 40, channels == 1 ? 1u : 3u);
        new byte[]
        {
            0xBF, 0xAA, 0x23, 0xE9, 0x58, 0xCB, 0x71, 0x44,
            0xA1, 0x19, 0xFF, 0xFA, 0x01, 0xE4, 0xCE, 0x62
        }.CopyTo(source, 44);
        WriteUInt32(source, 80, frames);
        WriteUInt32(source, 84, delay);
        if (loop is { } authoredLoop)
        {
            "smpl"u8.CopyTo(source.AsSpan(88));
            WriteUInt32(source, 92, 60);
            WriteUInt32(source, 108, 60);
            WriteUInt32(source, 124, 1);
            WriteUInt32(source, 128, 24);
            WriteUInt32(source, 140, authoredLoop.StartSampleFrame + delay);
            WriteUInt32(source, 144, authoredLoop.EndSampleFrameInclusive + delay);
            WriteUInt32(source, 152, authoredLoop.PlayCount);
        }

        "data"u8.CopyTo(source.AsSpan(dataOffset - 8));
        WriteUInt32(source, dataOffset - 4, (uint)dataBytes);
        source.AsSpan(dataOffset).Fill(0x3C);
        return source;
    }

    private static byte[] BuildRampWave(int channels, int frames)
    {
        var wave = BuildWave(44_100, channels, frames);
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var sample = (short)((frame * 13 + channel * 997) % 30000 - 15000);
                BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44 + (frame * channels + channel) * 2), sample);
            }
        }

        // Exercise arbitrary validated PCM data offsets and odd padded chunks.
        return InsertChunk(wave, 36, "JUNK\u0003\0\0\0abc\0"u8.ToArray());
    }

    private static byte[] InsertChunk(byte[] source, int offset, byte[] chunk)
    {
        var result = new byte[source.Length + chunk.Length];
        source.AsSpan(0, offset).CopyTo(result);
        chunk.CopyTo(result, offset);
        source.AsSpan(offset).CopyTo(result.AsSpan(offset + chunk.Length));
        WriteUInt32(result, 4, (uint)(result.Length - 8));
        return result;
    }

    private static Pcm16WavLoop? ReadWaveLoop(byte[] wave)
    {
        for (var offset = 12; offset + 8 <= wave.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 4));
            if (wave.AsSpan(offset, 4).SequenceEqual("smpl"u8))
            {
                Assert.Equal(60u, size);
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 36)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 48)));
                return new Pcm16WavLoop(
                    BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 52)),
                    BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 56)),
                    BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(offset + 64)));
            }

            offset = checked(offset + 8 + (int)size + ((int)size & 1));
        }

        return null;
    }

    private static void WriteUInt32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static byte[] BuildAt3(int formatTag = 0xFFFE, int sampleRate = 44_100, int channels = 1)
    {
        var data = new byte[128];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        "WAVEfmt "u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 52);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), (ushort)formatTag);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 248);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(36), 34);
        "fact"u8.CopyTo(data.AsSpan(72));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(76), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(80), 32);
        "data"u8.CopyTo(data.AsSpan(88));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(92), 32);
        data.AsSpan(96).Fill(0x3C);
        return data;
    }

    private static byte[] BuildWave(int sampleRate, int channels, int frames = 32)
    {
        var dataBytes = frames * channels * sizeof(short);
        var data = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        "WAVEfmt "u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), (uint)(sampleRate * channels * sizeof(short)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), (ushort)(channels * sizeof(short)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 16);
        "data"u8.CopyTo(data.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), (uint)dataBytes);
        for (var offset = 44; offset < data.Length; offset += sizeof(short))
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset), (short)((offset & 4) == 0 ? 1200 : -900));
        }

        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly CompressedAudioCancellationDirectory _owned = new();

        public TempDirectory(TestPaths paths)
        {
            _ = paths;
        }

        public string Path => _owned.Path;

        public void Dispose()
        {
            _owned.Dispose();
        }
    }
}
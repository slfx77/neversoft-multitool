using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

public sealed class SfdConverterTests
{
    private static readonly string[] ExpectedPsmfStreamMaps = ["-map", "0:v:0", "-map", "1:a:0"];

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ConvertToMp4_PassthroughMapsAllAudioForPathAndStdin(bool byteInput, bool previewQuality)
    {
        using var fixture = new ConversionFixture();
        var calls = 0;
        SfdConverter.FfmpegRunner runner =
            (_, arguments, outputPath, _, _, _, stdinData) =>
            {
                calls++;
                var inputArgument = byteInput ? "-" : fixture.InputPath;
                var preset = previewQuality ? "ultrafast" : "fast";
                Assert.Equal(
                    new[] { "-y", "-i", inputArgument, "-map", "0:v:0?", "-map", "0:a?",
                        "-c:v", "libx264", "-preset", preset, "-crf", "23", "-pix_fmt", "yuv420p",
                        "-movflags", "+faststart", "-c:a", "aac", "-b:a", "192k", outputPath },
                    arguments);
                if (byteInput)
                {
                    Assert.Equal(File.ReadAllBytes(fixture.InputPath), stdinData);
                }
                else
                {
                    Assert.Null(stdinData);
                }

                File.WriteAllBytes(outputPath, BuildMp4());
                return new SfdConvertResult { Success = true, OutputPath = outputPath };
            };

        var result = fixture.Convert(byteInput, runner, TestContext.Current.CancellationToken, previewQuality);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_PsmfStagesOmaAndMapsItsAudio(bool byteInput)
    {
        var root = Path.Combine(Path.GetTempPath(), $"nmt-psmf-map-{Guid.NewGuid():N}");
        var outputDirectory = Path.Combine(root, "output");
        var inputPath = Path.Combine(root, "movie.pmf");
        var input = PsmfTestBuilder.Create(2, 568, true);
        string? temporaryOma = null;
        Directory.CreateDirectory(root);
        File.WriteAllBytes(inputPath, input);

        try
        {
            SfdConverter.FfmpegRunner runner =
                (_, arguments, outputPath, _, _, _, stdinData) =>
                {
                    Assert.Equal(new[] { "-y", "-xerror", "-i", byteInput ? "-" : inputPath, "-i" },
                        arguments.Take(5));
                    Assert.Equal(ExpectedPsmfStreamMaps, arguments.Skip(6).Take(4));
                    Assert.DoesNotContain("0:a?", arguments);
                    Assert.Contains("-shortest", arguments);
                    Assert.Equal(byteInput, stdinData != null);
                    temporaryOma = arguments[5];
                    Assert.EndsWith(".oma", temporaryOma, StringComparison.OrdinalIgnoreCase);
                    Assert.True(File.Exists(temporaryOma));
                    Assert.True(File.ReadAllBytes(temporaryOma).AsSpan(0, 4).SequenceEqual("EA3\0"u8));

                    File.WriteAllBytes(outputPath, BuildMp4());
                    return new SfdConvertResult { Success = true, OutputPath = outputPath };
                };

            var result = byteInput
                ? SfdConverter.ConvertToMp4(
                    input,
                    "movie",
                    outputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    cancellationToken: TestContext.Current.CancellationToken)
                : SfdConverter.ConvertToMp4(
                    inputPath,
                    outputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.NotNull(temporaryOma);
            Assert.False(File.Exists(temporaryOma));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_VideoOnlyPsmfUsesExplicitNoAudioMap(bool byteInput)
    {
        var root = Path.Combine(Path.GetTempPath(), $"nmt-psmf-silent-map-{Guid.NewGuid():N}");
        var outputDirectory = Path.Combine(root, "output");
        var inputPath = Path.Combine(root, "movie.pmf");
        var input = PsmfTestBuilder.CreateVideoOnly();
        Directory.CreateDirectory(root);
        File.WriteAllBytes(inputPath, input);

        try
        {
            SfdConverter.FfmpegRunner runner =
                (_, arguments, outputPath, _, _, _, _) =>
                {
                    Assert.Equal(new[] { "-y", "-i", byteInput ? "-" : inputPath, "-map", "0:v:0", "-an" },
                        arguments.Take(6));
                    Assert.DoesNotContain("0:a?", arguments);
                    Assert.DoesNotContain(arguments, argument => argument.EndsWith(".oma", StringComparison.OrdinalIgnoreCase));
                    File.WriteAllBytes(outputPath, BuildMp4());
                    return new SfdConvertResult { Success = true, OutputPath = outputPath };
                };

            var result = byteInput
                ? SfdConverter.ConvertToMp4(
                    input,
                    "movie",
                    outputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    cancellationToken: TestContext.Current.CancellationToken)
                : SfdConverter.ConvertToMp4(
                    inputPath,
                    outputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_CancelledDuringProbeDoesNotLaunchFfmpeg(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        SfdProbeResult? CancelProbe()
        {
            cancellation.Cancel();
            return null;
        }

        SfdConverter.FfmpegRunner runner = (_, _, _, _, _, _, _) =>
            throw new InvalidOperationException("ffmpeg must not start after probe cancellation");
        var result = byteInput
            ? SfdConverter.ConvertToMp4(File.ReadAllBytes(fixture.InputPath), "movie", fixture.OutputDirectory,
                () => "synthetic-ffmpeg", _ => CancelProbe(), runner, cancellationToken: cancellation.Token)
            : SfdConverter.ConvertToMp4(fixture.InputPath, fixture.OutputDirectory,
                () => "synthetic-ffmpeg", _ => CancelProbe(), runner, cancellationToken: cancellation.Token);
        Assert.False(result.Success);
        Assert.Equal("Cancelled", result.ErrorMessage);
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
        Assert.Equal([fixture.OutputPath], Directory.GetFiles(fixture.OutputDirectory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_FailedFfmpegPreservesExistingDestination(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        string? stagedPath = null;
        var validMp4 = BuildMp4();

        SfdConverter.FfmpegRunner runner =
            (_, _, outputPath, _, _, _, stdinData) =>
            {
                stagedPath = outputPath;
                Assert.Equal(byteInput, stdinData != null);
                File.WriteAllBytes(outputPath, validMp4);
                return new SfdConvertResult { ErrorMessage = "synthetic ffmpeg failure" };
            };

        var result = fixture.Convert(byteInput, runner, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("synthetic ffmpeg failure", result.ErrorMessage);
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
        AssertStagedSiblingWasCleaned(stagedPath, fixture.OutputDirectory);
    }

    /// <summary>Preserves ordinary conversion outcomes and exact thrown failures while a locked MP4 stage awaits retry.</summary>
    /// <param name="byteInput">True supplies borrowed bytes; false supplies the original physical path.</param>
    /// <param name="outcome">The returned failure/cancellation or thrown failure/cancellation exercised by the encoder seam.</param>
    /// <returns>Completion after unlocking and explicitly retiring the retained stage without changing the destination.</returns>
    [Theory]
    [InlineData(false, "failure")]
    [InlineData(false, "cancel")]
    [InlineData(false, "exception")]
    [InlineData(false, "cancel-exception")]
    [InlineData(true, "failure")]
    [InlineData(true, "cancel")]
    [InlineData(true, "exception")]
    [InlineData(true, "cancel-exception")]
    public async Task ConvertToMp4_LockedStageRetainsOrdinaryOutcomeAndRetries(bool byteInput, string outcome)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows file-share deletion semantics.");
            return;
        }

        using var fixture = new ConversionFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var originalFailure = new IOException("synthetic ffmpeg failure");
        var canceledFailure = new OperationCanceledException("fixture cancellation", cancellation.Token);
        FileStream? held = null;
        IAsyncDisposable? retirement = null;
        string? stage = null;
        SfdConverter.FfmpegRunner runner = (_, _, output, _, _, _, _) =>
        {
            stage = output;
            File.WriteAllBytes(output, BuildMp4());
            held = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (outcome == "exception")
            {
                throw originalFailure;
            }
            if (outcome == "cancel-exception")
            {
                cancellation.Cancel();
                throw canceledFailure;
            }
            if (outcome == "cancel")
            {
                cancellation.Cancel();
                return new SfdConvertResult { Success = true, OutputPath = output };
            }
            return new SfdConvertResult { ErrorMessage = originalFailure.Message };
        };
        try
        {
            var failure = Assert.ThrowsAny<Exception>(() => fixture.Convert(byteInput, runner, cancellation.Token));
            retirement = VideoConversionOperation.GetRetirement(failure);
            Assert.NotNull(retirement);
            Assert.Same(retirement, VideoConversionOperation.GetRetirement(failure));
            if (outcome == "exception")
            {
                Assert.Same(originalFailure, failure);
            }
            else if (outcome == "cancel-exception")
            {
                Assert.Same(canceledFailure, failure);
                Assert.Equal(cancellation.Token, canceledFailure.CancellationToken);
            }
            else
            {
                Assert.IsType<IOException>(failure);
            }
            if (outcome is "exception" or "cancel-exception")
            {
                Assert.IsType<IOException>(failure.Data["SfdConverter.CleanupFailure"]);
            }
            var result = Assert.IsType<SfdConvertResult>(failure.Data[VideoConversionOperation.ConversionResultDataKey]);
            var expectedError = (outcome, byteInput) switch
            {
                ("cancel", _) or ("cancel-exception", false) => "Cancelled",
                ("cancel-exception", true) => canceledFailure.Message,
                _ => originalFailure.Message
            };
            Assert.False(result.Success);
            Assert.Equal(expectedError, result.ErrorMessage);
            Assert.Null(result.OutputPath);
            Assert.Equal(stage, failure.Data["SfdConverter.StagedOutputPath"]);
            Assert.True(File.Exists(stage));
            Assert.Equal(fixture.ExistingBytes,
                await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));

            await Assert.ThrowsAsync<IOException>(async () => await retirement.DisposeAsync());
            Assert.True(File.Exists(stage));
            await held!.DisposeAsync();
            held = null;
            await retirement.DisposeAsync();
            await retirement.DisposeAsync();
            AssertStagedSiblingWasCleaned(stage, fixture.OutputDirectory);
            Assert.Equal(fixture.ExistingBytes,
                await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
        }
    }

    /// <summary>Retains generated audio cleanup separately from an already published successful MP4.</summary>
    /// <param name="byteInput">True supplies borrowed PSMF bytes; false supplies the original physical PSMF path.</param>
    /// <returns>Completion after explicit audio-retirement retry preserves the successful output and original source.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConvertToMp4_LockedPreparedAudioRetainsPublishedSuccessAndRetries(bool byteInput)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows file-share deletion semantics.");
            return;
        }

        using var fixture = new ConversionFixture();
        var inputPath = Path.ChangeExtension(fixture.InputPath, ".pmf");
        var input = PsmfTestBuilder.Create(2, 568, true);
        await File.WriteAllBytesAsync(inputPath, input, TestContext.Current.CancellationToken);
        var mp4 = BuildMp4();
        FileStream? held = null;
        IAsyncDisposable? retirement = null;
        string? audio = null;
        string? stage = null;
        SfdConverter.FfmpegRunner runner = (_, arguments, output, _, _, _, _) =>
        {
            audio = arguments[5];
            Assert.EndsWith(".oma", audio, StringComparison.OrdinalIgnoreCase);
            held = new FileStream(audio, FileMode.Open, FileAccess.Read, FileShare.Read);
            stage = output;
            File.WriteAllBytes(output, mp4);
            return new SfdConvertResult { Success = true, OutputPath = output };
        };
        try
        {
            var failure = Assert.Throws<IOException>(() =>
            {
                if (byteInput)
                {
                    SfdConverter.ConvertToMp4(input, "movie", fixture.OutputDirectory, () => "synthetic-ffmpeg",
                        _ => null, runner, cancellationToken: TestContext.Current.CancellationToken);
                }
                else
                {
                    SfdConverter.ConvertToMp4(inputPath, fixture.OutputDirectory, () => "synthetic-ffmpeg",
                        _ => null, runner, cancellationToken: TestContext.Current.CancellationToken);
                }
            });
            retirement = VideoConversionOperation.GetRetirement(failure);
            Assert.NotNull(retirement);
            var result = Assert.IsType<SfdConvertResult>(failure.Data[VideoConversionOperation.ConversionResultDataKey]);
            Assert.True(result.Success);
            Assert.Equal(fixture.OutputPath, result.OutputPath);
            Assert.Null(result.ErrorMessage);
            Assert.Equal(audio, failure.Data["SfdConverter.PreparedAudioPath"]);
            Assert.Equal(stage, failure.Data["SfdConverter.StagedOutputPath"]);
            Assert.True(File.Exists(audio));
            Assert.False(File.Exists(stage));
            Assert.Equal(mp4,
                await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));

            await Assert.ThrowsAsync<IOException>(async () => await retirement.DisposeAsync());
            await held!.DisposeAsync();
            held = null;
            await retirement.DisposeAsync();
            await retirement.DisposeAsync();
            Assert.False(File.Exists(audio));
            Assert.Equal(mp4,
                await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));
            Assert.Equal(input, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
            if (audio is not null && File.Exists(audio))
            {
                File.Delete(audio);
            }
        }
    }

    /// <summary>Preserves recursive cleanup of an injected private stage directory without deleting the destination directory.</summary>
    /// <param name="byteInput">True supplies borrowed bytes; false supplies the original physical path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_DirectoryStageIsRemovedWithoutChangingDestination(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        string? stage = null;
        SfdConverter.FfmpegRunner runner = (_, _, output, _, _, _, _) =>
        {
            stage = output;
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, "partial.mp4"), BuildMp4());
            return new SfdConvertResult { ErrorMessage = "synthetic directory stage" };
        };

        var result = fixture.Convert(byteInput, runner, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("synthetic directory stage", result.ErrorMessage);
        AssertStagedSiblingWasCleaned(stage, fixture.OutputDirectory);
        Assert.True(Directory.Exists(fixture.OutputDirectory));
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
    }

    /// <summary>Accepts an already absent stage parent without retaining cleanup or changing an unrelated prior destination.</summary>
    /// <param name="byteInput">True supplies borrowed bytes; false supplies the original physical path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_RemovedStageParentPreservesOriginalFailure(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        // Only this separate, initially empty output child is removed; the prior destination remains outside it.
        var outputDirectory = Path.Combine(fixture.OutputDirectory, "removed-stage-parent");
        SfdConverter.FfmpegRunner runner = (_, _, output, _, _, _, _) =>
        {
            File.WriteAllBytes(output, BuildMp4());
            Directory.Delete(outputDirectory, recursive: true);
            return new SfdConvertResult { ErrorMessage = "synthetic encoder failure after parent removal" };
        };

        var result = byteInput
            ? SfdConverter.ConvertToMp4(File.ReadAllBytes(fixture.InputPath), "movie", outputDirectory,
                () => "synthetic-ffmpeg", _ => null, runner, cancellationToken: TestContext.Current.CancellationToken)
            : SfdConverter.ConvertToMp4(fixture.InputPath, outputDirectory,
                () => "synthetic-ffmpeg", _ => null, runner, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("synthetic encoder failure after parent removal", result.ErrorMessage);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.True(Directory.Exists(fixture.OutputDirectory));
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_SuccessWithInvalidStagePreservesExistingDestination(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        string? stagedPath = null;

        SfdConverter.FfmpegRunner runner =
            (_, _, outputPath, _, _, _, _) =>
            {
                stagedPath = outputPath;
                File.WriteAllBytes(outputPath, [0x01, 0x02, 0x03]);
                return new SfdConvertResult { Success = true, OutputPath = outputPath };
            };

        var result = fixture.Convert(byteInput, runner, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(SfdConverter.InvalidMp4OutputError, result.ErrorMessage);
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
        AssertStagedSiblingWasCleaned(stagedPath, fixture.OutputDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_CancelledAfterFfmpegPreservesExistingDestination(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        string? stagedPath = null;

        SfdConverter.FfmpegRunner runner =
            (_, _, outputPath, _, _, _, _) =>
            {
                stagedPath = outputPath;
                File.WriteAllBytes(outputPath, BuildMp4());
                cancellation.Cancel();
                return new SfdConvertResult { Success = true, OutputPath = outputPath };
            };

        var result = fixture.Convert(byteInput, runner, cancellation.Token);

        Assert.False(result.Success);
        Assert.Equal("Cancelled", result.ErrorMessage);
        Assert.Equal(fixture.ExistingBytes, File.ReadAllBytes(fixture.OutputPath));
        AssertStagedSiblingWasCleaned(stagedPath, fixture.OutputDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToMp4_RecognizableStageAtomicallyReplacesDestination(bool byteInput)
    {
        using var fixture = new ConversionFixture();
        string? stagedPath = null;
        var validMp4 = BuildMp4("mp42");

        SfdConverter.FfmpegRunner runner =
            (_, arguments, outputPath, _, _, _, stdinData) =>
            {
                stagedPath = outputPath;
                Assert.Contains(outputPath, arguments);
                Assert.Equal(byteInput, stdinData != null);
                File.WriteAllBytes(outputPath, validMp4);
                return new SfdConvertResult { Success = true, OutputPath = outputPath };
            };

        var result = fixture.Convert(byteInput, runner, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(fixture.OutputPath, result.OutputPath);
        Assert.Equal(validMp4, File.ReadAllBytes(fixture.OutputPath));
        AssertStagedSiblingWasCleaned(stagedPath, fixture.OutputDirectory);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"streams\":[]}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"subtitle\"}]}")]
    [InlineData(
        "{\"streams\":[{\"codec_type\":\"audio\",\"codec_name\":\"adx\",\"sample_rate\":\"44100\",\"channels\":2}]}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"video\",\"width\":0,\"height\":240}]}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"video\",\"width\":320,\"height\":0}]}")]
    public void ParseProbeJson_WithoutUsableVideo_ReturnsNull(string json)
    {
        Assert.Null(SfdConverter.ParseProbeJson(json, "<stdin>", null, 123));
    }

    [Fact]
    public void ParseProbeJson_PssAudioFallbackWithoutVideo_ReturnsNull()
    {
        var pssAudio = new PssAudioExtractor.PssAudioProbeResult(
            "PSX ADPCM",
            48_000,
            2,
            0x800);

        var result = SfdConverter.ParseProbeJson("{\"streams\":[]}", "<stdin>", pssAudio, 123);

        Assert.Null(result);
    }

    [Fact]
    public void ParseProbeJson_UsableVideoPreservesPssAudioFallback()
    {
        const string json = "{\"streams\":[{\"codec_type\":\"video\",\"width\":320,\"height\":240}]}";
        var pssAudio = new PssAudioExtractor.PssAudioProbeResult(
            "PSX ADPCM",
            48_000,
            2,
            0x800);

        var result = SfdConverter.ParseProbeJson(json, "<stdin>", pssAudio, 123);

        Assert.NotNull(result);
        Assert.Equal(320, result.Width);
        Assert.Equal(240, result.Height);
        Assert.Null(result.VideoCodec);
        Assert.Equal(0d, result.FrameRate);
        Assert.Equal(TimeSpan.Zero, result.Duration);
        Assert.Equal("PSX ADPCM", result.AudioCodec);
        Assert.Equal(48_000, result.AudioSampleRate);
        Assert.Equal(2, result.AudioChannels);
        Assert.Equal(123, result.FileSize);
    }

    [Fact]
    public void ParseProbeJson_UsablePsmfVideoRestoresPrivateAtracMetadata()
    {
        const string json = "{\"streams\":[{\"codec_type\":\"video\",\"width\":480,\"height\":272}]}";
        var psmfAudio = new PsmfAudioProbeResult(
            true,
            0,
            495,
            1325,
            752,
            44_100,
            2,
            1325 * 2048 / 44_100.0);

        var result = SfdConverter.ParseProbeJson(json, "<stdin>", null, 123, psmfAudio);

        Assert.NotNull(result);
        Assert.Equal("atrac3p", result.AudioCodec);
        Assert.Equal(44_100, result.AudioSampleRate);
        Assert.Equal(2, result.AudioChannels);
    }

    [Fact]
    public void ParseProbeJson_InMemoryInput_UsesSuppliedByteLength()
    {
        const string json = """
                            {
                              "format": { "duration": "2.5" },
                              "streams": [
                                {
                                  "codec_type": "video",
                                  "codec_name": "mpeg1video",
                                  "width": 320,
                                  "height": 240,
                                  "r_frame_rate": "30000/1001"
                                },
                                {
                                  "codec_type": "audio",
                                  "codec_name": "adx",
                                  "sample_rate": "44100",
                                  "channels": 2
                                }
                              ]
                            }
                            """;

        var result = SfdConverter.ParseProbeJson(json, "<stdin>", null, 123);

        Assert.NotNull(result);
        Assert.Equal(123, result.FileSize);
        Assert.Equal(TimeSpan.FromSeconds(2.5), result.Duration);
        Assert.Equal(320, result.Width);
        Assert.Equal(240, result.Height);
        Assert.Equal(30000d / 1001d, result.FrameRate);
        Assert.Equal("mpeg1video", result.VideoCodec);
        Assert.Equal("adx", result.AudioCodec);
        Assert.Equal(44100, result.AudioSampleRate);
        Assert.Equal(2, result.AudioChannels);
    }

    private static byte[] BuildMp4(string majorBrand = "isom")
    {
        var data = new byte[24];
        BinaryPrimitives.WriteUInt32BigEndian(data, (uint)data.Length);
        "ftyp"u8.CopyTo(data.AsSpan(4));
        Encoding.ASCII.GetBytes(majorBrand).CopyTo(data, 8);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), 0x200);
        "isom"u8.CopyTo(data.AsSpan(16));
        "mp42"u8.CopyTo(data.AsSpan(20));
        return data;
    }

    private static void AssertStagedSiblingWasCleaned(string? stagedPath, string outputDirectory)
    {
        Assert.NotNull(stagedPath);
        Assert.Equal(outputDirectory, Path.GetDirectoryName(stagedPath));
        var leaf = Path.GetFileName(stagedPath);
        Assert.StartsWith(".", leaf, StringComparison.Ordinal);
        Assert.EndsWith(".tmp.mp4", leaf, StringComparison.Ordinal);
        Assert.True(Guid.TryParseExact(leaf[1..^".tmp.mp4".Length], "N", out _));
        Assert.False(File.Exists(stagedPath));
        Assert.False(Directory.Exists(stagedPath));
    }

    private sealed class ConversionFixture : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "nmt-sfd-output-" + Guid.NewGuid().ToString("N"));

        public ConversionFixture()
        {
            InputPath = Path.Combine(_root, "movie.sfd");
            OutputDirectory = Path.Combine(_root, "output");
            OutputPath = Path.Combine(OutputDirectory, "movie.mp4");
            ExistingBytes = [0xAA, 0xBB, 0xCC, 0xDD];

            Directory.CreateDirectory(OutputDirectory);
            File.WriteAllBytes(InputPath, [0x00, 0x00, 0x01, 0xBA]);
            File.WriteAllBytes(OutputPath, ExistingBytes);
        }

        public string InputPath { get; }
        public string OutputDirectory { get; }
        public string OutputPath { get; }
        public byte[] ExistingBytes { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        public SfdConvertResult Convert(
            bool byteInput,
            SfdConverter.FfmpegRunner runner,
            CancellationToken cancellationToken,
            bool previewQuality = false)
        {
            return byteInput
                ? SfdConverter.ConvertToMp4(
                    File.ReadAllBytes(InputPath),
                    "movie",
                    OutputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    previewQuality: previewQuality,
                    cancellationToken: cancellationToken)
                : SfdConverter.ConvertToMp4(
                    InputPath,
                    OutputDirectory,
                    () => "synthetic-ffmpeg",
                    _ => null,
                    runner,
                    previewQuality: previewQuality,
                    cancellationToken: cancellationToken);
        }
    }
}

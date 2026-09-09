using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

public sealed class SfdConverterMultiAudioTests(TestPaths paths)
{
    [Fact]
    public async Task ConvertToMp4_RealSixAudioBinkFromStdinRetainsEveryStream()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        Assert.SkipWhen(SfdConverter.FindFfmpeg(TestContext.Current.CancellationToken) == null, "ffmpeg is not installed");
        var ffprobe = SfdConverter.FindFfprobe(TestContext.Current.CancellationToken);
        Assert.SkipWhen(ffprobe == null, "ffprobe is not installed");
        var sourcePath = Path.Combine(paths.SampleBuildsDir!,
            "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)",
            "DATA", "MOVIES", "BIK", "cut_test_20_sec.bik.xen");
        Assert.SkipWhen(!File.Exists(sourcePath), "Bounded six-audio Bink fixture unavailable");
        var source = await File.ReadAllBytesAsync(sourcePath, TestContext.Current.CancellationToken);
        Assert.Equal(383464, source.Length);
        Assert.Equal("72D3724DDF668516460C44217BCE4E102D311F5227A0F4CF5BB4C7CAB153E8BA",
            Convert.ToHexString(SHA256.HashData(source)));
        Assert.True(FfmpegVideoFormats.IsBink(source));
        var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(8));
        var frameRateNumerator = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(28));
        var frameRateDenominator = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(32));
        Assert.Equal(600u, frameCount);
        Assert.Equal(2997u, frameRateNumerator);
        Assert.Equal(100u, frameRateDenominator);
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(40)));

        // Exercise the same byte/stdin overload used for archive-backed Bink,
        // rather than converting an extracted pathname and overlooking drift
        // between the two command builders. This is one fixed ~20-second fixture,
        // not an unbounded movie census. The raw header independently states six
        // audio streams; ffprobe verifies all six survive as encoded AAC tracks.
        var repository = Directory.GetParent(paths.SampleBuildsDir!)!.Parent!.FullName;
        var outputDirectory = Path.Combine(repository, "TestOutput", "sfd-multi-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);
        try
        {
            using var inputProbe = await ProbeStreams(ffprobe, sourcePath);
            var inputAudio = AudioStreams(inputProbe);
            Assert.Equal(6, inputAudio.Length);
            // The conversion tolerates missing duration metadata, so a timed-out
            // probe returning null must fail here rather than make the original
            // stdin deadlock look fixed just because ffmpeg subsequently works.
            var metadata = SfdConverter.Probe(source, TestContext.Current.CancellationToken);
            Assert.NotNull(metadata);
            Assert.Equal(source.LongLength, metadata.FileSize);
            // The literal header says 2997/100, not exactly 30 or 30000/1001.
            // Its 600 frames last 60000/2997 = 20.020020... seconds.
            Assert.Equal((double)frameRateNumerator / frameRateDenominator, metadata.FrameRate);
            var expectedSeconds = frameCount * (double)frameRateDenominator / frameRateNumerator;
            Assert.InRange(Math.Abs(metadata.Duration.TotalSeconds - expectedSeconds), 0, 0.000001);
            Assert.Equal(inputAudio[^1].GetProperty("codec_name").GetString(), metadata.AudioCodec);
            Assert.Equal(inputAudio[^1].GetProperty("channels").GetInt32(), metadata.AudioChannels);
            Assert.Equal(int.Parse(inputAudio[^1].GetProperty("sample_rate").GetString()!,
                CultureInfo.InvariantCulture), metadata.AudioSampleRate);

            var result = SfdConverter.ConvertToMp4(
                source,
                "six_audio_from_archive",
                outputDirectory,
                previewQuality: true,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.NotNull(result.OutputPath);

            using var outputProbe = await ProbeStreams(ffprobe, result.OutputPath);
            var outputAudio = AudioStreams(outputProbe);
            Assert.Equal(6, outputAudio.Length);
            for (var index = 0; index < inputAudio.Length; index++)
            {
                Assert.Equal("aac", outputAudio[index].GetProperty("codec_name").GetString());
                Assert.Equal(inputAudio[index].GetProperty("channels").GetInt32(),
                    outputAudio[index].GetProperty("channels").GetInt32());
                Assert.Equal(inputAudio[index].GetProperty("sample_rate").GetString(),
                    outputAudio[index].GetProperty("sample_rate").GetString());
                Assert.True(long.Parse(outputAudio[index].GetProperty("nb_frames").GetString()!,
                    CultureInfo.InvariantCulture) > 0);
            }

            var video = Assert.Single(outputProbe.RootElement.GetProperty("streams").EnumerateArray(),
                stream => stream.GetProperty("codec_type").GetString() == "video");
            Assert.Equal("h264", video.GetProperty("codec_name").GetString());
            Assert.Equal("600", video.GetProperty("nb_frames").GetString());
        }
        finally
        {
            Directory.Delete(outputDirectory, true);
        }
    }

    private static JsonElement[] AudioStreams(JsonDocument probe)
    {
        return probe.RootElement.GetProperty("streams").EnumerateArray()
            .Where(stream => stream.GetProperty("codec_type").GetString() == "audio").ToArray();
    }

    private static async Task<JsonDocument> ProbeStreams(string ffprobe, string path)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
            {
                FileName = ffprobe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
        foreach (var argument in new[] { "-v", "error", "-show_streams", "-of", "json", path })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var error = await stderr;
            Assert.True(process.ExitCode == 0, error);
            return JsonDocument.Parse(await stdout);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            throw;
        }
    }
}
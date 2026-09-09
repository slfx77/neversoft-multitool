using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class StrictFfmpegAudioConverterTests
{
    [Theory]
    [InlineData("path")]
    [InlineData("bytes")]
    [InlineData("ffmpeg")]
    [InlineData("ffmpeg-xerror")]
    [InlineData("pcm-validation")]
    public void PreCanceledBridge_DoesNotTouchMissingPaths(string route)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var missing = Path.Combine(directory.Path, "absent", "input.bin");
        var output = Path.Combine(directory.Path, "output");
        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            switch (route)
            {
                case "path":
                    StrictFfmpegAudioConverter.ConvertPath(missing, "converted", output,
                        8000, 1, "test", cancellationToken: cancellation.Token);
                    break;
                case "bytes":
                    StrictFfmpegAudioConverter.ConvertBytes(null!, ".bin", "converted", output,
                        8000, 1, "test", cancellationToken: cancellation.Token);
                    break;
                case "ffmpeg":
                    StrictFfmpegAudioConverter.RunFfmpeg(missing, output, out _, cancellation.Token);
                    break;
                case "ffmpeg-xerror":
                    StrictFfmpegAudioConverter.RunFfmpegWithXError(missing, output, out _, cancellation.Token);
                    break;
                case "pcm-validation":
                    XmaRiffAudio.IsPcm16WaveFile(missing, 8000, 1, cancellation.Token);
                    break;
                default: throw new InvalidOperationException($"Unexpected conversion route: {route}");
            }
        });
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Theory]
    [InlineData(false, "success")]
    [InlineData(true, "success")]
    [InlineData(false, "false")]
    [InlineData(true, "false")]
    [InlineData(false, "throw")]
    [InlineData(true, "throw")]
    [InlineData(false, "invalid")]
    [InlineData(true, "invalid")]
    [InlineData(false, "cancel-true")]
    [InlineData(true, "cancel-true")]
    [InlineData(false, "cancel-false")]
    [InlineData(true, "cancel-false")]
    [InlineData(false, "cancel-throw")]
    [InlineData(true, "cancel-throw")]
    public void Publication_PreservesSourcesAndCleansOwnedStages(bool bytes, string outcome)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        using var cancellation = new CancellationTokenSource();
        byte[] encoded = [1, 5, 9, 3, 7, 2];
        var source = Path.Combine(directory.Path, "input.encoded");
        File.WriteAllBytes(source, encoded);
        var destination = Path.Combine(directory.Path, "converted.wav");
        WavWriter.WritePcm16(destination, 8000, 1, [10, -20, 30]);
        var original = File.ReadAllBytes(destination);
        string? stagedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.Equal(directory.Path, Path.GetDirectoryName(input));
            Assert.Equal(directory.Path, Path.GetDirectoryName(output));
            Assert.NotEqual(destination, output);
            Assert.EndsWith(".tmp", output);
            stagedInput = input;
            stagedOutput = output;
            WavWriter.WritePcm16(output, 8000, 1, [1234, -5678, 9012]);
            error = "decoder refused";
            if (outcome.StartsWith("cancel-", StringComparison.Ordinal))
            {
                cancellation.Cancel();
            }

            if (outcome is "throw" or "cancel-throw")
            {
                throw new IOException("decoder IO failure");
            }

            if (outcome == "invalid")
            {
                File.WriteAllBytes(output, [0, 1, 2]);
            }

            return outcome is not ("false" or "cancel-false");
        }

        AudioConvertResult Convert()
        {
            return bytes
                ? StrictFfmpegAudioConverter.ConvertBytes(encoded, ".encoded", "converted", directory.Path,
                    8000, 1, "test", Transcode, cancellation.Token)
                : StrictFfmpegAudioConverter.ConvertPath(source, "converted", directory.Path,
                    8000, 1, "test", Transcode, cancellation.Token);
        }

        if (outcome.StartsWith("cancel-", StringComparison.Ordinal))
        {
            var canceled = Assert.ThrowsAny<OperationCanceledException>(Convert);
            Assert.Equal(cancellation.Token, canceled.CancellationToken);
        }
        else
        {
            var result = Convert();
            Assert.Equal(outcome == "success", result.Success);
            Assert.Equal(outcome == "success" ? 1 : 0, result.SamplesWritten);
        }

        Assert.Equal(1, calls);
        Assert.NotNull(stagedInput);
        Assert.NotNull(stagedOutput);
        Assert.Equal(encoded, File.ReadAllBytes(source));
        Assert.False(File.Exists(stagedOutput));
        Assert.Equal(!bytes, File.Exists(stagedInput));
        if (outcome == "success")
        {
            Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 8000, 1, cancellationToken: TestContext.Current.CancellationToken));
            Assert.NotEqual(original, File.ReadAllBytes(destination));
        }
        else
        {
            Assert.Equal(original, File.ReadAllBytes(destination));
        }

        Assert.Equal(new[] { destination, source }.Order(StringComparer.Ordinal),
            Directory.GetFiles(directory.Path).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("path-alias")]
    [InlineData("path-copy")]
    [InlineData("bytes-copy")]
    public void ProtectedInputDestination_IsRejectedBeforeDecoderLaunch(string route)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        byte[] encoded = [1, 2, 3, 4, 5];
        var destination = Path.Combine(directory.Path, "converted.wav");
        var source = route == "path-alias" ? destination : Path.Combine(directory.Path, "source.bin");
        File.WriteAllBytes(source, encoded);
        File.WriteAllBytes(destination, encoded);
        var originalFiles = Directory.GetFiles(directory.Path).Order(StringComparer.Ordinal).ToArray();
        var calls = 0;

        bool Transcode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Must not reach decoder";
            return false;
        }

        var result = route == "bytes-copy"
            ? StrictFfmpegAudioConverter.ConvertBytes(encoded, ".bin", "converted", directory.Path, 8000, 1, "test", Transcode, TestContext.Current.CancellationToken) : StrictFfmpegAudioConverter.ConvertPath(source, "converted", directory.Path, 8000, 1, "test", Transcode, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(0, calls);
        Assert.Equal(encoded, File.ReadAllBytes(source));
        Assert.Equal(encoded, File.ReadAllBytes(destination));
        Assert.Equal(originalFiles, Directory.GetFiles(directory.Path).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FfmpegArguments_AreLiteralAndForceWavForTransactionalTmpOutput(bool xerror)
    {
        const string input = "input with spaces & $() ' quotes.at3";
        const string output = "output with spaces & $() ' quotes.tmp";
        var info = StrictFfmpegAudioConverter.CreateStartInfo("ffmpeg test.exe", input, output, xerror);
        var expected = new List<string>
        {
            "-y", "-nostdin", "-loglevel", "error", "-i", input,
            "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-f", "wav", output
        };
        if (xerror)
        {
            expected.Insert(1, "-xerror");
        }

        Assert.Equal(expected, info.ArgumentList);
        Assert.Equal("", info.Arguments);
        Assert.False(info.UseShellExecute);
        Assert.False(info.RedirectStandardInput);
        Assert.False(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.True(info.CreateNoWindow);
    }
}
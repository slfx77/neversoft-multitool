// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks direct STR output and generated XA audio remain behind unfinished encoder work and ahead of the actual source stream.</summary>
public sealed class StrConversionRetirementTests
{
    private static readonly byte[] PartialOutput = [1, 2, 3];
    private static readonly byte[] ReplacementOutput = [9, 8, 7];

    /// <summary>A marked encoder error or cancellation retains the generated audio, partial MP4 and original source through exact failed-owner retries.</summary>
    /// <param name="cancel">Whether the original marked error is caller-requested cancellation.</param>
    /// <returns>Completion after the exact failure, ordered retry, generated-file deletion and source release are verified.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingEncoderRetainsGeneratedAudioOutputAndActualInput(bool cancel)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(frameCount: 2)) { MaximumRead = 7 };
        var inputPath = Path.Combine(directory.Path, "original space's.str");
        var destination = Path.Combine(directory.Path, "original space's.mp4");
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCleanup = new IOException("The STR encoder still borrows its original inputs.");
        Exception expected = cancel
            ? new OperationCanceledException("Original STR encoder cancellation.", cancellation.Token)
            : new IOException("Original STR encoder failure.");
        string? audio = null;
        string? scratch = null;
        var calls = 0;
        var upstream = new AudioConversionRetirementTestOwner(() =>
        {
            Assert.NotNull(audio);
            Assert.NotNull(scratch);
            Assert.True(File.Exists(audio));
            Assert.True(Directory.Exists(scratch));
            Assert.True(File.Exists(destination));
            Assert.Equal(PartialOutput, File.ReadAllBytes(destination));
            Assert.False(input.WasDisposed);
            Assert.True(input.CanRead);
        }, drain.Task, firstCleanup);
        StrConverter.EncoderRunner runner = (_, arguments, _, _, output, _, inputOwner, token) =>
        {
            calls++;
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(destination, output);
            Assert.NotNull(inputOwner);
            audio = Assert.Single(arguments, value => value.EndsWith(".wav", StringComparison.Ordinal));
            scratch = Path.GetDirectoryName(audio);
            Assert.Equal("audio.wav", Path.GetFileName(audio));
            Assert.True(File.Exists(audio));
            Assert.False(input.WasDisposed);
            File.WriteAllBytes(output, PartialOutput);
            expected.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(upstream, inputOwner);
            if (cancel)
            {
                cancellation.Cancel();
            }
            throw expected;
        };
        try
        {
            var actual = Assert.ThrowsAny<Exception>(() => StrConverter.ConvertToMp4Core(inputPath, directory.Path,
                () => "fixture-encoder", path =>
                {
                    Assert.Equal(inputPath, path);
                    return input;
                }, runner, cancellationToken: cancellation.Token));

            Assert.Same(expected, actual);
            if (actual is OperationCanceledException canceled)
            {
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
            }
            Assert.Equal(1, calls);
            Assert.Equal(destination, actual.Data[StrConverter.RetainedOutputPathDataKey]);
            Assert.Equal(scratch, actual.Data[StrConverter.RetainedScratchDirectoryDataKey]);
            var retirement = VideoConversionOperation.GetRetirement(actual);
            Assert.NotNull(retirement);
            Assert.Same(retirement, VideoConversionOperation.GetRetirement(actual));
            Assert.Equal(0, upstream.Attempts);
            Assert.True(File.Exists(audio));
            Assert.False(input.WasDisposed);

            var cleanup = await Assert.ThrowsAsync<IOException>(() => RetireAsync(retirement));
            Assert.Same(firstCleanup, cleanup);
            Assert.Equal(1, upstream.Attempts);
            Assert.True(File.Exists(audio));
            Assert.True(File.Exists(destination));
            Assert.False(input.WasDisposed);
            var retry = RetireAsync(retirement);
            Assert.False(retry.IsCompleted);
            Assert.True(File.Exists(audio));
            Assert.True(File.Exists(destination));
            Assert.False(input.WasDisposed);
            drain.TrySetResult();
            await retry.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(2, upstream.Attempts);
            Assert.Equal(1, upstream.Completions);
            Assert.False(File.Exists(audio));
            Assert.False(Directory.Exists(scratch));
            Assert.False(File.Exists(destination));
            Assert.True(input.WasDisposed);
            await RetireAsync(retirement);
            Assert.Equal(2, upstream.Attempts);
            Assert.Equal(1, calls);
        }
        finally
        {
            drain.TrySetResult();
            await RetireFinallyAsync(expected);
        }
    }

    /// <summary>Ordinary encoder outcomes preserve literal options and direct-output publication, then release generated audio and the original input.</summary>
    /// <param name="success">Whether encoding confirms the directly written MP4 as a successful output.</param>
    /// <returns>Completion after the unchanged argument tokens, result and final source ownership are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryResultKeepsLiteralOptionsAndExistingDirectOutputPolicy(bool success)
    {
        using var directory = new VideoConversionTestDirectory();
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(frameCount: 2));
        var inputPath = Path.Combine(directory.Path, "source space's.str");
        var outputPath = Path.Combine(directory.Path, "chosen space's.mp4");
        string? audio = null;
        StrConverter.EncoderRunner runner = (executable, arguments, _, metadata, output, _, inputOwner, token) =>
        {
            Assert.Equal("fixture-encoder", executable);
            Assert.Equal(TestContext.Current.CancellationToken, token);
            Assert.Equal(2, metadata.FrameCount);
            Assert.Equal(outputPath, output);
            audio = Assert.Single(arguments, value => value.EndsWith(".wav", StringComparison.Ordinal));
            string[] expectedArguments = ["-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "16x16", "-r", "15.00",
                "-i", "pipe:0", "-i", audio, "-c:v", "libx264", "-preset", "fast", "-crf", "23", "-pix_fmt", "yuv420p",
                "-movflags", "+faststart", "-c:a", "aac", "-b:a", "128k", "-shortest", output];
            Assert.Equal(expectedArguments, arguments);
            Assert.True(File.Exists(audio));
            File.WriteAllBytes(output, PartialOutput);
            Assert.NotNull(inputOwner);
            RetireAsync(inputOwner).GetAwaiter().GetResult();
            Assert.False(input.WasDisposed);
            return new SfdConvertResult
            {
                Success = success,
                OutputPath = success ? output : null,
                ErrorMessage = success ? null : "Original ordinary encoding failure.",
                BlackFramesSubstituted = 1
            };
        };

        var result = StrConverter.ConvertToMp4Core(inputPath, directory.Path, () => "fixture-encoder", _ => input,
            runner, outputStem: "chosen space's", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(success, result.Success);
        Assert.Equal(success ? outputPath : null, result.OutputPath);
        Assert.Equal(success ? null : "Original ordinary encoding failure.", result.ErrorMessage);
        Assert.Equal(1, result.BlackFramesSubstituted);
        Assert.True(input.WasDisposed);
        Assert.NotNull(audio);
        Assert.False(File.Exists(audio));
        Assert.False(Directory.Exists(Path.GetDirectoryName(audio)));
        Assert.Equal(success, File.Exists(outputPath));
        if (success)
        {
            Assert.Equal(PartialOutput, await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>A failed scratch deletion must not cause a later retry to delete a replacement at an already retired output path.</summary>
    /// <returns>Completion after a real Windows sharing violation, successful retry and source-last release are checked.</returns>
    [Fact]
    public async Task ScratchRetryPreservesReplacementAtAlreadyRetiredOutputPath()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows sharing violations are required; POSIX permits unlinking an open file.");
        using var directory = new VideoConversionTestDirectory();
        using var input = new StrObservedStream(PartialOutput);
        var output = Path.Combine(directory.Path, "owned.mp4");
        var scratch = Path.Combine(directory.Path, "scratch");
        Directory.CreateDirectory(scratch);
        var blockedPath = Path.Combine(scratch, "audio.wav");
        await File.WriteAllBytesAsync(output, PartialOutput, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(blockedPath, PartialOutput, TestContext.Current.CancellationToken);
        var files = new StrConversionFiles(output) { ScratchDirectory = scratch };
        files.RequireRetirement();
        var owner = new MediaInputOwner(files, input);
        try
        {
            await using (var held = new FileStream(blockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Assert.ThrowsAsync<IOException>(() => RetireAsync(owner));
                Assert.False(File.Exists(output));
                Assert.True(File.Exists(blockedPath));
                Assert.True(Directory.Exists(scratch));
                Assert.False(input.WasDisposed);
                await File.WriteAllBytesAsync(output, ReplacementOutput, TestContext.Current.CancellationToken);
            }

            await RetireAsync(owner);

            Assert.False(Directory.Exists(scratch));
            Assert.True(input.WasDisposed);
            Assert.Equal(ReplacementOutput, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            await RetireAsync(owner);
            Assert.Equal(ReplacementOutput, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        }
        finally
        {
            await RetireAsync(owner);
        }
    }

    /// <summary>Consumes exactly one fresh disposal operation for each deliberate retry of the existing retained owner.</summary>
    /// <param name="owner">The same ordered owner, which provides a new ValueTask for each attempt.</param>
    /// <returns>The exact completion or failure of this individual attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();

    /// <summary>Unblocks and retires only a failure already produced by this fixture if an assertion interrupts its normal retry sequence.</summary>
    /// <param name="failure">The original failure whose existing marker retains the precise encoder and inputs.</param>
    /// <returns>Completion after bounded observation of the retained owner, allowing its single configured first failure.</returns>
    private static async Task RetireFinallyAsync(Exception failure)
    {
        if (VideoConversionOperation.GetRetirement(failure) is not { } retirement)
        {
            return;
        }
        try
        {
            await RetireAsync(retirement).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        catch (IOException)
        {
            await RetireAsync(retirement).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }
}

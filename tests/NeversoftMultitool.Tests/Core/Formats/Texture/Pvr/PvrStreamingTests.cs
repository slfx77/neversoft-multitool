// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;

/// <summary>Checks original-source streaming, literal pixels and ordered retirement through actual PVR entrypoints.</summary>
public sealed class PvrStreamingTests
{
    /// <summary>A seekable cursor starts at its remaining PVR range rather than decoding its unrelated prefix.</summary>
    [Fact]
    public void SeekableSourceUsesRemainingRangeAndExactRectanglePixels()
    {
        byte[] prefix = [0x11, 0x22, 0x33, 0x44, 0x55];
        byte[] bytes = [.. prefix, .. PvrStreamingTestData.Rectangle()];
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2) { Position = prefix.Length };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var result = PvrFileDecoder.DecodeToRgba(source, TestContext.Current.CancellationToken);

        Assert.True(result.HasValue);
        var decoded = result.GetValueOrDefault();
        Assert.Equal(2, decoded.Width);
        Assert.Equal(2, decoded.Height);
        Assert.True(decoded.Rgba.AsSpan().SequenceEqual(PvrStreamingTestData.RectanglePixels));
        Assert.Equal(original, bytes);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A forward-only fragmented source produces literal pixels without a whole-payload source read.</summary>
    [Fact]
    public void FragmentedForwardOnlySourceUsesBoundedReads()
    {
        var bytes = PvrStreamingTestData.Rectangle();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 1, seekable: false);
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var result = PvrFileDecoder.DecodeToRgba(source, TestContext.Current.CancellationToken);

        Assert.True(result.HasValue);
        Assert.True(result.GetValueOrDefault().Rgba.AsSpan().SequenceEqual(PvrStreamingTestData.RectanglePixels));
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Fragmented source mip previews retain literal authored levels and match the existing byte-array route.</summary>
    /// <param name="vq">Whether the source stores vector-quantized levels instead of twiddled pixels.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamedMipLevelsKeepLiteralPixelsAndLegacyParity(bool vq)
    {
        var bytes = vq ? PvrStreamingTestData.Vq() : PvrStreamingTestData.Twiddled(true);
        var original = bytes.ToArray();
        var legacy = PvrFileDecoder.DecodePreviewImages(bytes, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        using var source = new WavePassThroughTestSource("authored-mips.pvr", () => cursor);

        var images = PvrFileDecoder.DecodePreviewImages(source, TestContext.Current.CancellationToken);

        Assert.NotNull(legacy);
        Assert.NotNull(images);
        Assert.Equal(vq ? 2 : 3, images.Count);
        AssertSolid(images[0], 4, [255, 0, 0, 255]);
        AssertSolid(images[1], 2, [0, 255, 0, 255]);
        if (!vq)
        {
            AssertSolid(images[2], 1, [0, 0, 255, 255]);
        }
        Assert.Equal(legacy.Count, images.Count);
        for (var index = 0; index < images.Count; index++)
        {
            Assert.Equal(legacy[index].Width, images[index].Width);
            Assert.Equal(legacy[index].Height, images[index].Height);
            Assert.True(legacy[index].Pixels.Span.SequenceEqual(images[index].Pixels.Span));
        }
        Assert.Equal(original, bytes);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The explicit-offset mip overload borrows its caller's reader and never closes that reader or stream.</summary>
    [Fact]
    public void BorrowedReaderDecodesOffsetWithoutClosingCaller()
    {
        byte[] prefix = [0x17, 0x28, 0x39];
        byte[] bytes = [.. prefix, .. PvrStreamingTestData.Twiddled(true)];
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2) { Position = 1 };
        using var reader = new BinaryReader(cursor, Encoding.UTF8, leaveOpen: true);

        var images = PvrFileDecoder.DecodePreviewImages(reader, prefix.Length, TestContext.Current.CancellationToken);

        Assert.NotNull(images);
        Assert.Equal(3, images.Count);
        AssertSolid(images[0], 4, [255, 0, 0, 255]);
        AssertSolid(images[1], 2, [0, 255, 0, 255]);
        AssertSolid(images[2], 1, [0, 0, 255, 255]);
        Assert.False(cursor.Closed);
        cursor.Position = 0;
        Assert.Equal(prefix[0], reader.ReadByte());
    }

    /// <summary>Pre-cancellation retains the caller's token and does not admit a source cursor.</summary>
    [Fact]
    public void PreCanceledSourceNeverOpensInput()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        using var source = new WavePassThroughTestSource("original.pvr", () =>
            throw new InvalidOperationException("A canceled PVR request opened its source."));

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            PvrFileDecoder.DecodePreviewImages(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during fragmented input capture preserves its exact token and retires the original cursor.</summary>
    [Fact]
    public void CancellationDuringSourceReadClosesCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = PvrStreamingTestData.Twiddled();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            PvrFileDecoder.DecodeToRgba(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An ordinary read failure retains its exact exception while successful cursor cleanup needs no retry owner.</summary>
    [Fact]
    public void ReadFailurePreservesIdentityAndClosesInput()
    {
        var failure = new IOException("Original PVR read failed.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle()) { ReadFailure = failure };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            PvrFileDecoder.DecodePreviewImages(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Null(PvrFileDecoder.GetInputRetirement(actual));
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A read failure remains primary while one cached owner retries only its independently failed cursor close.</summary>
    /// <returns>Completion after the exact pending input has retired.</returns>
    [Fact]
    public async Task ReadAndCloseFailuresRetainOriginalCausesAndRetryOwner()
    {
        var readFailure = new IOException("Original PVR read failed.");
        var closeFailure = new IOException("Original PVR close failed.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            ReadFailure = readFailure, CloseFailure = closeFailure, CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            PvrFileDecoder.DecodeToRgba(source, TestContext.Current.CancellationToken));

        Assert.Same(readFailure, actual);
        Assert.Contains(actual.Data.Values.Cast<object>(), value => ReferenceEquals(value, closeFailure)
            || value is AggregateException aggregate && aggregate.Flatten().InnerExceptions.Contains(closeFailure));
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        var retirement = PvrFileDecoder.GetInputRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, PvrFileDecoder.GetInputRetirement(actual));

        await RetireAsync(retirement);
        await RetireAsync(retirement);

        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A failed encoded-input close preserves existing PNG bytes and permits explicit cleanup without re-export.</summary>
    /// <returns>Completion after the captured original cursor closes successfully on retry.</returns>
    [Fact]
    public async Task CloseFailurePreventsPngPublicationAndPreservesExistingOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "original.png");
        byte[] previous = [0x37, 0x48, 0x59];
        await File.WriteAllBytesAsync(path, previous, TestContext.Current.CancellationToken);
        var closeFailure = new IOException("Original PVR close failed before PNG publication.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 1,
            BeforeClose = () => Assert.Equal(previous, File.ReadAllBytes(path))
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            PvrFileDecoder.DecodeToPng(source, path, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, actual);
        Assert.Equal(previous, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.False(cursor.Closed);
        var retirement = PvrFileDecoder.GetInputRetirement(actual);
        Assert.NotNull(retirement);
        await RetireAsync(retirement);
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(previous, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Successful PNG writing begins only after encoded input closes and retains each literal rectangle pixel.</summary>
    [Fact]
    public void SuccessfulPngIsPublishedAfterInputCloses()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "result.png");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            BeforeClose = () => Assert.False(File.Exists(path))
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        Assert.True(PvrFileDecoder.DecodeToPng(source, path, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        using var image = Image.Load<Rgba32>(path);
        Assert.Equal(2, image.Width);
        Assert.Equal(2, image.Height);
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), image[1, 0]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), image[0, 1]);
        Assert.Equal(new Rgba32(255, 255, 255, 255), image[1, 1]);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation raised by successful cursor retirement prevents PNG publication and retains the caller's token.</summary>
    [Fact]
    public void CancellationDuringSuccessfulClosePreservesExistingPng()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "previous.png");
        byte[] previous = [0x47, 0x58, 0x69];
        File.WriteAllBytes(path, previous);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            BeforeClose = () =>
            {
                Assert.Equal(previous, File.ReadAllBytes(path));
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            PvrFileDecoder.DecodeToPng(source, path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Null(PvrFileDecoder.GetInputRetirement(actual));
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(previous, File.ReadAllBytes(path));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A completed PVR item retains original marked cancellation before the parallel loop normalizes its terminal cancellation.</summary>
    /// <returns>Completion after the preserved input owner receives its explicit retirement attempt.</returns>
    [Fact]
    public async Task ParallelCancellationRetainsMarkedPvrFailureBeforeNormalization()
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "not-created");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var original = new OperationCanceledException("Original PVR read cancellation.", cancellation.Token);
        var closeFailure = new IOException("Original PVR close failed during cancellation.");
        var bytes = PvrStreamingTestData.Rectangle();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2) { CloseFailure = closeFailure };
        cursor.AfterRead = _ =>
        {
            cancellation.Cancel();
            throw original;
        };
        using var source = new WavePassThroughTestSource("original.pvr", () => cursor);
        var request = new TextureExtractionRequest(source, source.EntryName, source.EntryName,
            TextureFileFormat.Pvr, output, true, false, false);
        Exception? completedFailure = null;
        IAsyncDisposable? retainedInput = null;
        var plan = new ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>([request], 1,
            completed: item =>
            {
                completedFailure = item.Result.Failure;
                if (completedFailure is not null)
                {
                    retainedInput = PvrFileDecoder.GetInputRetirement(completedFailure);
                }
            });

        var receipt = await new ParallelOperation<TextureExtractionRequest, TextureExtractionAttempt>(
            new TextureBatchExtractionOperation()).ExecuteAsync(plan, cancellation.Token);

        var item = Assert.Single(receipt.Results);
        Assert.Same(request, item.Input);
        Assert.Same(original, completedFailure);
        Assert.Same(original, item.Result.Failure);
        Assert.Equal(cancellation.Token, original.CancellationToken);
        Assert.Contains(original.Data.Values.Cast<object>(), value => ReferenceEquals(value, closeFailure));
        Assert.Equal(new TextureExtractionResult(0, 0, false, false, original.Message), item.Result.Result);
        Assert.Equal(1, receipt.ProcessedCount);
        Assert.IsAssignableFrom<OperationCanceledException>(receipt.ExecutionFailure);
        Assert.NotNull(retainedInput);
        Assert.Same(retainedInput, PvrFileDecoder.GetInputRetirement(original));
        await RetireAsync(retainedInput);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The existing malformed-input null result still closes its cursor without disposing the borrowed source.</summary>
    [Fact]
    public void UnavailableResultClosesInput()
    {
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Malformed());
        using var source = new WavePassThroughTestSource("malformed.pvr", () => cursor);

        Assert.Null(PvrFileDecoder.DecodeToRgba(source, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The preview adapter holds its exact source prerequisite until repeated failed cursor cleanup succeeds.</summary>
    /// <returns>Completion after cursor-first and source-last retirement, with no repeated successful source release.</returns>
    [Fact]
    public async Task PreviewInputRetainsSourceUntilExactFailedCursorCloses()
    {
        var closeFailure = new IOException("Original PVR preview cursor remains active.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 2
        };
        using var source = new WavePassThroughTestSource("preview.pvr", () => cursor);
        var sourcePrerequisite = new AudioConversionRetirementTestOwner(() => Assert.True(cursor.Closed), Task.CompletedTask);
        var input = new PvrPreviewInput(MediaInputLease.Own(sourcePrerequisite));

        var original = Assert.Throws<IOException>(() =>
            PvrFileDecoder.DecodeToRgba(source, TestContext.Current.CancellationToken));
        input.CaptureFailure(original);
        var firstRetry = await Assert.ThrowsAnyAsync<Exception>(() => RetireAsync(input));

        Assert.Same(closeFailure, original);
        Assert.True(ReferenceEquals(closeFailure, firstRetry) || firstRetry is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions.Contains(closeFailure));
        Assert.False(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(0, sourcePrerequisite.Attempts);

        await RetireAsync(input);
        await RetireAsync(input);

        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, sourcePrerequisite.Attempts);
        Assert.Equal(1, sourcePrerequisite.Completions);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Closed admission retains an actual failed PVR cursor before its source until explicit cleanup succeeds.</summary>
    /// <returns>Completion after Shared retires the rejected preview's cursor and original source exactly once.</returns>
    [Fact]
    public async Task ClosedPreviewAdmissionRetainsFailedCursorBeforeSource()
    {
        var token = TestContext.Current.CancellationToken;
        var deadline = TimeSpan.FromSeconds(30);
        var closeFailure = new IOException("Rejected PVR cursor remains active.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 2
        };
        using var source = new WavePassThroughTestSource("rejected-preview.pvr", () => cursor);
        var sourcePrerequisite = new AudioConversionRetirementTestOwner(() => Assert.True(cursor.Closed), Task.CompletedTask);
        var input = new PvrPreviewInput(MediaInputLease.Own(sourcePrerequisite));
        var original = Assert.Throws<IOException>(() => PvrFileDecoder.DecodeToRgba(source, token));
        input.CaptureFailure(original);
        var jobs = new LatestOnlyJob(1);
        await RetireAsync(jobs);
        Task run = Task.CompletedTask;
        var actionCalled = false;
        try
        {
            run = jobs.RunOwnedRetainedOnContextAsync(_ =>
            {
                actionCalled = true;
                return Task.CompletedTask;
            }, input, token);
            var failure = await Assert.ThrowsAsync<AggregateException>(() => run.WaitAsync(deadline, token));

            Assert.Contains(failure.Flatten().InnerExceptions, item => ReferenceEquals(item, closeFailure));
            Assert.Contains(failure.Flatten().InnerExceptions, item => item is ObjectDisposedException);
            Assert.False(actionCalled);
            Assert.True(jobs.HasRetainedInputs);
            Assert.False(cursor.Closed);
            Assert.Equal(2, cursor.DisposeAttempts);
            Assert.Equal(0, sourcePrerequisite.Attempts);
            var drainFailure = await Record.ExceptionAsync(() => jobs.CancelAndDrainAsync().WaitAsync(deadline, token));
            Assert.NotNull(drainFailure);
            Assert.True(ReferenceEquals(closeFailure, drainFailure) || drainFailure is AggregateException aggregate
                && aggregate.Flatten().InnerExceptions.Contains(closeFailure));
            Assert.Equal(2, cursor.DisposeAttempts);

            await jobs.RetryRetainedInputCleanupAsync().WaitAsync(deadline, token);
            await jobs.RetryRetainedInputCleanupAsync().WaitAsync(deadline, token);

            Assert.False(jobs.HasRetainedInputs);
            Assert.True(cursor.Closed);
            Assert.Equal(3, cursor.DisposeAttempts);
            Assert.Equal(1, sourcePrerequisite.Attempts);
            Assert.Equal(1, sourcePrerequisite.Completions);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        finally
        {
            cursor.CloseFailuresRemaining = 0;
            await Record.ExceptionAsync(() => run);
            await Record.ExceptionAsync(() => jobs.CancelAndDrainAsync());
            await jobs.RetryRetainedInputCleanupAsync();
            await RetireAsync(jobs);
        }
    }

    /// <summary>Accepted PVR preparation keeps its marked cursor and original source through cancellation and ordered retry.</summary>
    /// <returns>Completion after actual decoder preparation drains and its exact failed input cleanup succeeds.</returns>
    [Fact]
    public async Task AcceptedPreviewDrainRetriesCursorBeforeOriginalSource()
    {
        var token = TestContext.Current.CancellationToken;
        var deadline = TimeSpan.FromSeconds(30);
        var closeFailure = new IOException("Accepted PVR cursor remains active.");
        using var cursor = new AudioRetirementTestStream(PvrStreamingTestData.Rectangle())
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 2
        };
        using var source = new WavePassThroughTestSource("accepted-preview.pvr", () => cursor);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actionDrained = false;
        var sourcePrerequisite = new AudioConversionRetirementTestOwner(() =>
        {
            Assert.True(actionDrained);
            Assert.True(cursor.Closed);
        }, Task.CompletedTask);
        var input = new PvrPreviewInput(MediaInputLease.Own(sourcePrerequisite));
        var jobs = new LatestOnlyJob(1);
        Task run = Task.CompletedTask;
        Task drain = Task.CompletedTask;
        try
        {
            run = jobs.RunOwnedRetainedOnContextAsync(async selection =>
            {
                var original = Assert.Throws<IOException>(() => PvrFileDecoder.DecodeToRgba(source, selection));
                input.CaptureFailure(original);
                entered.TrySetResult();
                await release.Task.WaitAsync(deadline, token);
                actionDrained = true;
            }, input, token);
            await entered.Task.WaitAsync(deadline, token);
            drain = jobs.CancelAndDrainAsync();

            Assert.False(drain.IsCompleted);
            Assert.True(jobs.HasRetainedInputs);
            Assert.False(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Equal(0, sourcePrerequisite.Attempts);
            release.TrySetResult();
            var runFailure = await Record.ExceptionAsync(() => run.WaitAsync(deadline, token));
            Assert.NotNull(runFailure);
            Assert.True(ReferenceEquals(closeFailure, runFailure) || runFailure is AggregateException aggregate
                && aggregate.Flatten().InnerExceptions.Contains(closeFailure));
            Assert.NotNull(await Record.ExceptionAsync(() => drain.WaitAsync(deadline, token)));
            Assert.True(actionDrained);
            Assert.True(jobs.HasRetainedInputs);
            Assert.Equal(2, cursor.DisposeAttempts);
            Assert.Equal(0, sourcePrerequisite.Attempts);

            await jobs.RetryRetainedInputCleanupAsync().WaitAsync(deadline, token);

            Assert.False(jobs.HasRetainedInputs);
            Assert.True(cursor.Closed);
            Assert.Equal(3, cursor.DisposeAttempts);
            Assert.Equal(1, sourcePrerequisite.Attempts);
            Assert.Equal(1, sourcePrerequisite.Completions);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        finally
        {
            cursor.CloseFailuresRemaining = 0;
            release.TrySetResult();
            await Record.ExceptionAsync(() => run);
            await Record.ExceptionAsync(() => drain);
            await Record.ExceptionAsync(() => jobs.CancelAndDrainAsync());
            await jobs.RetryRetainedInputCleanupAsync();
            await RetireAsync(jobs);
        }
    }

    /// <summary>A fresh drain joins a late rejected PVR input's active source cleanup after historic shutdown completed.</summary>
    /// <returns>Completion after rejected preparation stays unopened and Shared releases its pending original source.</returns>
    [Fact]
    public async Task FreshPreviewDrainJoinsLateRejectedSourceCleanup()
    {
        var token = TestContext.Current.CancellationToken;
        var deadline = TimeSpan.FromSeconds(30);
        using var source = new WavePassThroughTestSource("unopened-preview.pvr", () =>
            throw new InvalidOperationException("Rejected preparation opened its original source."));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sourcePrerequisite = new AudioConversionRetirementTestOwner(() => Assert.Equal(0, source.Opens), release.Task);
        var input = new PvrPreviewInput(MediaInputLease.Own(sourcePrerequisite));
        var jobs = new LatestOnlyJob(1);
        var shutdown = RetireAsync(jobs);
        await shutdown.WaitAsync(deadline, token);
        Task run = Task.CompletedTask;
        Task drain = Task.CompletedTask;
        var actionCalled = false;
        try
        {
            run = jobs.RunOwnedRetainedOnContextAsync(_ =>
            {
                actionCalled = true;
                return Task.CompletedTask;
            }, input, token);
            await sourcePrerequisite.AttemptStarted.WaitAsync(deadline, token);
            drain = jobs.CancelAndDrainAsync();

            Assert.True(shutdown.IsCompletedSuccessfully);
            Assert.False(run.IsCompleted);
            Assert.False(drain.IsCompleted);
            Assert.True(jobs.HasRetainedInputs);
            Assert.Equal(0, sourcePrerequisite.Completions);
            release.TrySetResult();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => run.WaitAsync(deadline, token));
            await drain.WaitAsync(deadline, token);

            Assert.False(actionCalled);
            Assert.False(jobs.HasRetainedInputs);
            Assert.Equal(1, sourcePrerequisite.Attempts);
            Assert.Equal(1, sourcePrerequisite.Completions);
            Assert.Equal(0, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        finally
        {
            release.TrySetResult();
            await Record.ExceptionAsync(() => run);
            await Record.ExceptionAsync(() => drain);
            await Record.ExceptionAsync(() => jobs.CancelAndDrainAsync());
            await jobs.RetryRetainedInputCleanupAsync();
            await RetireAsync(jobs);
        }
    }

    /// <summary>Checks an authored solid surface against its independently supplied literal color.</summary>
    /// <param name="image">The actual decoded image.</param>
    /// <param name="dimension">The expected width and height.</param>
    /// <param name="color">The four literal RGBA channel values.</param>
    private static void AssertSolid(DecodedImage image, int dimension, ReadOnlySpan<byte> color)
    {
        Assert.Equal(dimension, image.Width);
        Assert.Equal(dimension, image.Height);
        Assert.Equal(dimension * dimension * 4, image.Pixels.Length);
        for (var index = 0; index < image.Pixels.Length; index += 4)
        {
            Assert.True(image.Pixels.Span.Slice(index, 4).SequenceEqual(color));
        }
    }

    /// <summary>Converts one newly requested retirement attempt to a Task without consuming its ValueTask twice.</summary>
    /// <param name="resource">The same retained owner whose failed attempt is explicitly retryable.</param>
    /// <returns>Completion of this individual attempt, preserving its original failure or cancellation.</returns>
    private static Task RetireAsync(IAsyncDisposable resource) => resource.DisposeAsync().AsTask();
}

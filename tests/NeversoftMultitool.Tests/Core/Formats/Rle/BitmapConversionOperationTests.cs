using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Verifies bitmap adapter failures and cancellation through the shared sequential batch operation.</summary>
public sealed class BitmapConversionOperationTests
{
    /// <summary>The production registration retains scalar dimensions, output pixels and borrowed source access.</summary>
    /// <returns>Completion after the registered converter writes and validates one bounded synthetic bitmap.</returns>
    [Fact]
    public async Task Registry_ConvertsOriginalSourceAndReportsScalarDimensions()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("original.bmr", BuildBmr());
        var output = Path.Combine(scratch.Path, "planned.png");
        var registry = new CapabilityRegistry();
        BitmapConversionOperations.Register(registry);

        var result = await registry.ExecuteAsync<BitmapConversionRequest, BitmapConversionOutcome>(
            BitmapConversionOperations.ConvertId, new BitmapConversionRequest(source, 1, output),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal((1, 1, 1), (result.Width, result.Height, result.LevelsWritten));
        Assert.False(result.WidthAutoDetected);
        Assert.Null(result.InputRetirement);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(TestContext.Current.CancellationToken, source.OpenToken);
        using var image = await Image.LoadAsync<Rgb24>(output, TestContext.Current.CancellationToken);
        Assert.Equal(new Rgb24(248, 0, 0), image[0, 0]);
    }

    /// <summary>The same registration preserves recoverable GUI input errors and original strict CLI exceptions.</summary>
    /// <returns>Completion after both explicit caller policies have left the destination untouched.</returns>
    [Fact]
    public async Task Registry_ExplicitFailurePolicyPreservesOriginalIoException()
    {
        using var scratch = new ScratchDirectory();
        var expected = new IOException("Original missing bitmap input.");
        using var source = new WavePassThroughTestSource("missing.png", () => throw expected);
        var output = Path.Combine(scratch.Path, "not-created", "missing.png");
        var request = new BitmapConversionRequest(source, null, output);

        var recovered = await BitmapConversionOperations.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var actual = await Assert.ThrowsAsync<IOException>(() => BitmapConversionOperations.ExecuteAsync(
            request with { FailurePolicy = BitmapConversionFailurePolicy.Propagate },
            TestContext.Current.CancellationToken));

        Assert.False(recovered.Success);
        Assert.Equal(expected.Message, recovered.ErrorMessage);
        Assert.Null(recovered.InputRetirement);
        Assert.Same(expected, actual);
        Assert.Equal(2, source.Opens);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
    }

    /// <summary>A recoverable marked failure retains its actual input owner ahead of the original source lease.</summary>
    /// <returns>Completion after a failed retirement attempt and an explicit ordered retry.</returns>
    [Fact]
    public async Task Registry_RecoveredFailureRetainsOrderedRetryBeforeSourceRelease()
    {
        using var scratch = new ScratchDirectory();
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order, failures: 1);
        var sourceLease = new AssetInputAsyncRetirementFixture("source", order);
        var expected = new IOException("Original bitmap preparation failure.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        using var source = new WavePassThroughTestSource("broken.png", () => throw expected);
        var output = Path.Combine(scratch.Path, "not-created", "broken.png");

        var result = await BitmapConversionOperations.ExecuteAsync(new BitmapConversionRequest(source, null, output),
            TestContext.Current.CancellationToken);
        var input = Assert.IsAssignableFrom<IAsyncDisposable>(result.InputRetirement);
        Assert.Same(input, BitmapConversion.GetRetirement(expected));
        await using var owner = new MediaInputOwner(input, sourceLease);
        var cleanup = await Assert.ThrowsAsync<IOException>(() => owner.DisposeAsync().AsTask());

        Assert.Same(pending.Failure, cleanup);
        Assert.False(result.Success);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.Equal(["snapshot"], order);
        Assert.Equal(0, sourceLease.SuccessfulDisposals);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));

        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.Equal(["snapshot", "snapshot", "source"], order);
        Assert.Equal(1, pending.SuccessfulDisposals);
        Assert.Equal(1, sourceLease.SuccessfulDisposals);
    }

    /// <summary>Marked cooperative cancellation survives the owning job's dropped exception and retains input before source.</summary>
    /// <returns>Completion after cancellation accounting and explicit ordered retirement retry.</returns>
    [Fact]
    public async Task OwningJob_CancellationCapturesMarkedInputBeforeItsExceptionIsConsumed()
    {
        using var scratch = new ScratchDirectory();
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order, failures: 1);
        var sourceLease = new AssetInputAsyncRetirementFixture("source", order);
        var primary = new IOException("Original bitmap read failed while cancellation was requested.");
        primary.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        await using var job = new OwnedSequentialJob<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConversionOperation());
        using var source = new WavePassThroughTestSource("cancel.png", () =>
        {
            job.Cancel();
            throw primary;
        });
        var collected = new HashSet<IAsyncDisposable>(ReferenceEqualityComparer.Instance);
        var request = new BitmapConversionRequest(source, null, Path.Combine(scratch.Path, "not-created", "cancel.png"))
        {
            RetainCancellationRetirement = owner => collected.Add(owner)
        };

        var result = await job.RunAsync(
            new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>([request]),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(OperationJobOutcome.Canceled, result.Outcome);
        Assert.Empty(result.Results);
        Assert.Null(result.ExecutionFailure);
        var input = Assert.Single(collected);
        Assert.Same(input, BitmapConversion.GetRetirement(primary));
        Assert.Equal(0, pending.Attempts);
        Assert.Equal(0, sourceLease.Attempts);
        await using var owner = new MediaInputOwner(input, sourceLease);
        Assert.Same(pending.Failure, await Assert.ThrowsAsync<IOException>(() => owner.DisposeAsync().AsTask()));
        Assert.Equal(0, sourceLease.SuccessfulDisposals);
        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.Equal(["snapshot", "snapshot", "source"], order);
        Assert.Equal(1, sourceLease.SuccessfulDisposals);
        Assert.False(source.Disposed);
    }

    /// <summary>The direct registration preserves a marked cancellation's original identity, token and owner.</summary>
    /// <returns>Completion after the captured input is explicitly retired without creating output.</returns>
    [Fact]
    public async Task Registry_MarkedCancellationKeepsOriginalExceptionAndRetirement()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order);
        var expected = new OperationCanceledException(cancellation.Token);
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        using var source = new WavePassThroughTestSource("cancel.png", () =>
        {
            cancellation.Cancel();
            throw expected;
        });
        IAsyncDisposable? retained = null;
        var output = Path.Combine(scratch.Path, "not-created", "cancel.png");
        var request = new BitmapConversionRequest(source, null, output)
        {
            RetainCancellationRetirement = owner => retained = owner
        };

        var actual = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            BitmapConversionOperations.ExecuteAsync(request, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(retained);
        Assert.Same(owner, BitmapConversion.GetRetirement(actual));
        Assert.Same(pending, actual.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        Assert.False(source.Disposed);
        await owner.DisposeAsync();
        Assert.Equal(["snapshot"], order);
    }

    /// <summary>The optional observer receives the original marked failure before ordinary recovery creates a scalar outcome.</summary>
    /// <returns>Completion after the unchanged failed outcome and explicit retirement of the same captured prerequisite.</returns>
    [Fact]
    public async Task Registry_FailureObserverReceivesOriginalMarkedExceptionBeforeRecovery()
    {
        using var scratch = new ScratchDirectory();
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order);
        var expected = new IOException("Original bitmap failure observed before recovery.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        using var source = new WavePassThroughTestSource("observed.png", () => throw expected);
        var output = Path.Combine(scratch.Path, "not-created", "observed.png");
        var observed = new List<Exception>();
        IAsyncDisposable? observedRetirement = null;
        var cancellationCallbacks = 0;
        var request = new BitmapConversionRequest(source, null, output)
        {
            CaptureInputFailure = error =>
            {
                observed.Add(error);
                Assert.Same(expected, error);
                Assert.Same(pending, error.Data["SeekableInputSnapshot.InputRetirement"]);
                Assert.Equal(0, pending.Attempts);
                observedRetirement = BitmapConversion.GetRetirement(error);
            },
            RetainCancellationRetirement = _ => cancellationCallbacks++
        };

        var result = await BitmapConversionOperations.ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.Same(expected, Assert.Single(observed));
        Assert.False(result.Success);
        Assert.Equal((0, 0, 0), (result.LevelsWritten, result.Width, result.Height));
        Assert.False(result.WidthAutoDetected);
        Assert.Equal(expected.Message, result.ErrorMessage);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(result.InputRetirement);
        Assert.Same(observedRetirement, retirement);
        Assert.Same(retirement, BitmapConversion.GetRetirement(expected));
        Assert.Equal(0, cancellationCallbacks);
        Assert.Equal(0, pending.Attempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        await retirement.DisposeAsync();
        Assert.Equal(1, pending.SuccessfulDisposals);
        Assert.Equal("snapshot", Assert.Single(order));
    }

    /// <summary>The original failure observer precedes legacy retirement notification and preserves markers through own-token normalization.</summary>
    /// <returns>Completion after the unchanged cancellation token, original inner failure and captured owner are verified and retired.</returns>
    [Fact]
    public async Task Registry_CancellationObserverPrecedesRetirementCallbackAndPreservesOriginalFailure()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order);
        var expected = new IOException("Original bitmap failure observed while cancellation was requested.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        using var source = new WavePassThroughTestSource("cancel-observed.png", () =>
        {
            cancellation.Cancel();
            throw expected;
        });
        var output = Path.Combine(scratch.Path, "not-created", "cancel-observed.png");
        Exception? observed = null;
        IAsyncDisposable? observedRetirement = null;
        IAsyncDisposable? retained = null;
        var callbackStage = 0;
        var request = new BitmapConversionRequest(source, null, output)
        {
            CaptureInputFailure = error =>
            {
                Assert.Equal(0, callbackStage);
                callbackStage = 1;
                observed = error;
                Assert.Same(expected, error);
                Assert.Same(pending, error.Data["SeekableInputSnapshot.InputRetirement"]);
                Assert.Equal(0, pending.Attempts);
                observedRetirement = BitmapConversion.GetRetirement(error);
            },
            RetainCancellationRetirement = owner =>
            {
                Assert.Equal(1, callbackStage);
                callbackStage = 2;
                Assert.Same(expected, observed);
                Assert.Same(observedRetirement, owner);
                Assert.Equal(0, pending.Attempts);
                retained = owner;
            }
        };

        var actual = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            BitmapConversionOperations.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(2, callbackStage);
        Assert.Same(expected, observed);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Same(expected, actual.InnerException);
        Assert.Same(pending, actual.Data["SeekableInputSnapshot.InputRetirement"]);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(retained);
        Assert.Same(observedRetirement, retirement);
        Assert.Same(retirement, BitmapConversion.GetRetirement(actual));
        Assert.Equal(0, pending.Attempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        await retirement.DisposeAsync();
        Assert.Equal(1, pending.SuccessfulDisposals);
        Assert.Equal("snapshot", Assert.Single(order));
    }

    /// <summary>Decode and source-read failures remain per-item outcomes, allowing a later valid bitmap to be written.</summary>
    [Fact]
    public async Task Batch_DecodeAndReadFailures_ContinueToValidOutput()
    {
        using var scratch = new ScratchDirectory();
        var malformed = new ObservedSource("broken.rle", "NOPE"u8.ToArray());
        var missing = new FileSystemAssetSource(Path.Combine(scratch.Path, "missing.bmr"));
        var valid = new ObservedSource("valid.bmr", BuildBmr());
        BitmapConversionRequest[] plans =
        [
            new(malformed, 1, Path.Combine(scratch.Path, "malformed", "broken.png")),
            new(missing, 1, Path.Combine(scratch.Path, "missing", "missing.png")),
            new(valid, 1, Path.Combine(scratch.Path, "successful", "valid.png"))
        ];
        var completed = new List<SequentialOperationItemResult<BitmapConversionRequest, BitmapConversionOutcome>>();
        var request = new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>(
            plans, completed: completed.Add);
        var operation = new SequentialOperation<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConversionOperation());

        var results = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(3, results.Count);
        Assert.Equal(results, completed);
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Equal(index, results[index].Index);
            Assert.Same(plans[index], results[index].Input);
        }

        Assert.False(results[0].Result.Success);
        Assert.Equal(0, results[0].Result.LevelsWritten);
        Assert.NotNull(results[0].Result.ErrorMessage);
        Assert.False(results[1].Result.Success);
        Assert.Equal(0, results[1].Result.LevelsWritten);
        Assert.NotNull(results[1].Result.ErrorMessage);
        Assert.True(results[2].Result.Success, results[2].Result.ErrorMessage);
        Assert.Equal(1, results[2].Result.LevelsWritten);
        Assert.Null(results[2].Result.ErrorMessage);
        Assert.Equal(1, malformed.OpenCount);
        Assert.Equal(1, valid.OpenCount);
        Assert.Equal(TestContext.Current.CancellationToken, valid.OpenToken);
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[0].OutputPath)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
        Assert.Equal(plans[2].OutputPath,
            Assert.Single(Directory.EnumerateFiles(scratch.Path, "*", SearchOption.AllDirectories)));
        using var png = await Image.LoadAsync<Rgb24>(plans[2].OutputPath, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (png.Width, png.Height));
        Assert.Equal(new Rgb24(248, 0, 0), png[0, 0]);
    }

    /// <summary>Cancellation from the completion observer retains the completed PNG and prevents opening the next source.</summary>
    [Fact]
    public async Task Batch_CancellationAfterCompletion_PreservesOutputAndDoesNotReadLaterItem()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = new ObservedSource("first.bmr", BuildBmr());
        var later = new ObservedSource("later.bmr", BuildBmr());
        BitmapConversionRequest[] plans =
        [
            new(first, 1, Path.Combine(scratch.Path, "completed", "first.png")),
            new(later, 1, Path.Combine(scratch.Path, "not-started", "later.png"))
        ];
        var completed = new List<SequentialOperationItemResult<BitmapConversionRequest, BitmapConversionOutcome>>();
        byte[]? completedBytes = null;
        var request = new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>(
            plans, completed: item =>
            {
                completed.Add(item);
                completedBytes = File.ReadAllBytes(item.Input.OutputPath);
                cancellation.Cancel();
            });
        var operation = new SequentialOperation<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConversionOperation());

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            operation.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        var observed = Assert.Single(completed);
        Assert.Equal(0, observed.Index);
        Assert.Same(plans[0], observed.Input);
        Assert.True(observed.Result.Success, observed.Result.ErrorMessage);
        Assert.Equal(1, observed.Result.LevelsWritten);
        Assert.Equal(1, first.OpenCount);
        Assert.Equal(cancellation.Token, first.OpenToken);
        Assert.Equal(0, later.OpenCount);
        Assert.NotNull(completedBytes);
        Assert.Equal(completedBytes,
            await File.ReadAllBytesAsync(plans[0].OutputPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(plans[1].OutputPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
        Assert.Equal(plans[0].OutputPath,
            Assert.Single(Directory.EnumerateFiles(scratch.Path, "*", SearchOption.AllDirectories)));
        using var png = await Image.LoadAsync<Rgb24>(plans[0].OutputPath, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (png.Width, png.Height));
        Assert.Equal(new Rgb24(248, 0, 0), png[0, 0]);
    }

    /// <summary>Builds one red RGBA5551 pixel with the BMR format's required eight trailing padding bytes.</summary>
    private static byte[] BuildBmr() =>
        [0x1F, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // Red RGBA5551 pixel and eight padding bytes.

    /// <summary>Provides synthetic archive-style input while recording cursor opens and rejecting legacy or companion reads.</summary>
    private sealed class ObservedSource(string name, byte[] data) : AssetSource
    {
        public int OpenCount { get; private set; }
        public CancellationToken OpenToken { get; private set; }
        public override string DisplayName => "synthetic.wad::" + name;
        public override string EntryName => name;

        /// <summary>Records the open request and supplies a new read-only cursor over the synthetic encoded bitmap.</summary>
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            OpenCount++;
            OpenToken = cancellationToken;
            return new MemoryStream(data, writable: false);
        }

        /// <summary>Rejects the legacy byte-array path so these tests require the conversion operation to open a cursor.</summary>
        public override byte[] ReadBytes() =>
            throw new InvalidOperationException("Conversion must use the source cursor.");

        /// <summary>Rejects companion probes because every bitmap fixture is self-contained.</summary>
        public override bool CompanionExists(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects exact-name companion reads that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects broader companion searches that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");
    }

    /// <summary>Owns an isolated directory under the repository's TestOutput root with guarded recursive cleanup.</summary>
    private sealed class ScratchDirectory : IDisposable
    {
        private const string Prefix = "bitmap-operation-tests-";
        private readonly string _outputRoot;

        /// <summary>Locates the repository from the test binary and creates a uniquely named output directory.</summary>
        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                    || !Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.Combine(directory.FullName, "TestOutput");
                Path = System.IO.Path.Combine(_outputRoot, Prefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        /// <summary>Deletes this test's output only after the shared cleanup helper validates its parent and name.</summary>
        public void Dispose() => TestDirectoryCleanup.Delete(Path, _outputRoot, Prefix);
    }
}

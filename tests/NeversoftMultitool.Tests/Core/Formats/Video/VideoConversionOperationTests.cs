using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises the actual NMT adapter and registered Shared batch without invoking FFmpeg or reading media.</summary>
public sealed class VideoConversionOperationTests
{
    /// <summary>The existing override receives the exact path, destination and token and returns its original diagnostic object.</summary>
    [Fact]
    public async Task OverrideRetainsExactResultAndBorrowsSource()
    {
        using var source = new VideoConversionTestSource("unopened/input/INTRO.bik.xen");
        var token = TestContext.Current.CancellationToken;
        var expected = new SfdConvertResult
        {
            Success = true, OutputPath = "destination/planned-output.mp4", ErrorMessage = "Retained diagnostic [Ω]",
            BlackFramesSubstituted = 7
        };
        var request = new VideoConversionRequest(source, "INTRO.bik.xen", "language/en/INTRO.bik.xen",
            "destination", "planned-output");
        var calls = 0;
        var operation = new VideoConversionOperation((path, destination, actualToken) =>
        {
            calls++;
            Assert.Equal(source.FileSystemPath, path);
            Assert.Equal(request.OutputDirectory, destination);
            Assert.Equal(token, actualToken);
            return expected;
        });

        var result = await operation.ExecuteAsync(request, token);

        Assert.Same(expected, result);
        Assert.Equal(1, calls);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
        Assert.Same(source, request.Source);
        Assert.Equal("language/en/INTRO.bik.xen", request.RelativePath);
        Assert.Equal("planned-output", request.OutputStem);
    }

    /// <summary>Already accepted cancellation reaches no conversion callback and preserves the exact caller token.</summary>
    [Fact]
    public async Task PreCanceledAdapterDoesNotInvokeOverride()
    {
        using var source = new VideoConversionTestSource("not-opened.bik");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var calls = 0;
        var operation = new VideoConversionOperation((_, _, _) =>
        {
            calls++;
            return new SfdConvertResult { Success = true };
        });
        var request = new VideoConversionRequest(source, "intro.bik", "intro.bik", "destination");

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>The loose-file override cannot accidentally consume or stage an archive-backed source.</summary>
    [Fact]
    public async Task ArchiveOverrideRejectsWithoutReadingOrDisposingSource()
    {
        using var source = new VideoConversionTestSource(null);
        var calls = 0;
        var operation = new VideoConversionOperation((_, _, _) =>
        {
            calls++;
            return new SfdConvertResult { Success = true };
        });
        var request = new VideoConversionRequest(source, "intro.bik", "nested/intro.bik", "destination");

        await Assert.ThrowsAsync<InvalidOperationException>(() => operation.ExecuteAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(0, calls);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>A registered batch preserves duplicate display names, ordered occurrences, returned failures and successful output bytes.</summary>
    [Fact]
    public async Task RegistryRetainsMixedResultsPlansAndSuccessfulOutputs()
    {
        using var directory = new VideoConversionTestDirectory();
        using var first = new VideoConversionTestSource("source-a/intro.bik");
        using var second = new VideoConversionTestSource("source-b/intro.bik");
        using var third = new VideoConversionTestSource("source-c/intro.bik");
        var sources = new[] { first, second, third };
        var successA = new SfdConvertResult { Success = true, OutputPath = Path.Combine(directory.Path, "a.mp4"), BlackFramesSubstituted = 2 };
        var failure = new SfdConvertResult { Success = false, ErrorMessage = "Unresolved companion [Ω]", BlackFramesSubstituted = 4 };
        var successC = new SfdConvertResult { Success = true, OutputPath = Path.Combine(directory.Path, "c.mp4") };
        var expected = new[] { successA, failure, successC };
        var plans = sources.Select((source, index) => new VideoConversionRequest(source, "intro.bik",
            $"language-{index}/intro.bik", directory.Path, $"planned-{index}")).ToList();
        var observed = new List<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>();
        var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(plans, completed: observed.Add);
        var retainedPlans = plans.ToArray();
        plans.Clear();
        var calls = 0;
        var registry = VideoConversionOperations.Create((path, destination, token) =>
        {
            var index = calls++;
            Assert.Equal(sources[index].FileSystemPath, path);
            Assert.Equal(directory.Path, destination);
            Assert.Equal(TestContext.Current.CancellationToken, token);
            var result = expected[index];
            if (result.Success)
            {
                File.WriteAllBytes(result.OutputPath!, new byte[] { checked((byte)(31 + index)), 0, 255 });
            }
            return result;
        });
        Assert.Equal(VideoConversionOperations.BatchId, Assert.Single(registry.ListExecutable()).Id);

        var results = await ExecuteBatchAsync(registry, request, TestContext.Current.CancellationToken);

        Assert.Equal(3, calls);
        Assert.Equal(3, results.Count);
        Assert.Equal(results, observed);
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Equal(index, results[index].Index);
            Assert.Same(retainedPlans[index], results[index].Input);
            Assert.Same(sources[index], results[index].Input.Source);
            Assert.Equal($"language-{index}/intro.bik", results[index].Input.RelativePath);
            Assert.Equal($"planned-{index}", results[index].Input.OutputStem);
            Assert.Same(expected[index], results[index].Result);
            Assert.Equal(0, sources[index].Reads);
            Assert.Equal(0, sources[index].Disposals);
        }
        Assert.Equal(new byte[] { 31, 0, 255 }, await File.ReadAllBytesAsync(successA.OutputPath!, TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 33, 0, 255 }, await File.ReadAllBytesAsync(successC.OutputPath!, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(directory.Path).Length);
    }

    /// <summary>Cancellation after a returned result preserves written outputs and prior mixed observations while preventing later work.</summary>
    [Fact]
    public async Task RegistryCancellationRetainsPartialOutputsAndExactToken()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var source = new VideoConversionTestSource("borrowed/intro.bik");
        var plans = Enumerable.Range(0, 4).Select(index => new VideoConversionRequest(source, "intro.bik",
            $"occurrence-{index}/intro.bik", directory.Path, $"planned-{index}")).ToArray();
        var observed = new List<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>();
        var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(plans, completed: observed.Add);
        var earlyPath = Path.Combine(directory.Path, "early.mp4");
        var latePath = Path.Combine(directory.Path, "written-before-cancel.mp4");
        var expected = new[]
        {
            new SfdConvertResult { Success = true, OutputPath = earlyPath },
            new SfdConvertResult { Success = false, ErrorMessage = "Expected per-item failure" },
            new SfdConvertResult { Success = true, OutputPath = latePath }
        };
        var calls = 0;
        var registry = VideoConversionOperations.Create((path, destination, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(source.FileSystemPath, path);
            Assert.Equal(directory.Path, destination);
            var index = calls++;
            Assert.InRange(index, 0, 2);
            if (index != 1)
            {
                File.WriteAllBytes(expected[index].OutputPath!, new byte[] { checked((byte)(81 + index)) });
            }
            if (index == 2)
            {
                cancellation.Cancel();
            }
            return expected[index];
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteBatchAsync(registry, request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(3, calls);
        Assert.Equal(2, observed.Count);
        Assert.Same(expected[0], observed[0].Result);
        Assert.Same(expected[1], observed[1].Result);
        Assert.Same(plans[0], observed[0].Input);
        Assert.Same(plans[1], observed[1].Input);
        Assert.Equal(new byte[] { 81 }, await File.ReadAllBytesAsync(earlyPath, TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 83 }, await File.ReadAllBytesAsync(latePath, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(directory.Path).Length);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>An unrelated contract cannot bypass the registered batch and reach the converter.</summary>
    [Fact]
    public async Task RegistryRejectsWrongContractBeforeConversion()
    {
        using var source = new VideoConversionTestSource("borrowed/intro.bik");
        var calls = 0;
        var registry = VideoConversionOperations.Create((_, _, _) =>
        {
            calls++;
            return new SfdConvertResult { Success = true };
        });
        var request = new VideoConversionRequest(source, "intro.bik", "intro.bik", "destination");

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ExecuteAsync<VideoConversionRequest, SfdConvertResult>(
            VideoConversionOperations.BatchId, request, TestContext.Current.CancellationToken));

        Assert.Equal(0, calls);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Uses the exact registry contract consumed by both CLI and GUI rather than invoking a replacement loop.</summary>
    /// <param name="registry">The real NMT registration.</param><param name="request">The captured source plan.</param>
    /// <param name="token">The unchanged caller token.</param><returns>The real shared batch task.</returns>
    private static Task<IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>> ExecuteBatchAsync(
        CapabilityRegistry registry, SequentialOperationRequest<VideoConversionRequest, SfdConvertResult> request, CancellationToken token)
        => registry.ExecuteAsync<SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
            IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
            VideoConversionOperations.BatchId, request, token);
}

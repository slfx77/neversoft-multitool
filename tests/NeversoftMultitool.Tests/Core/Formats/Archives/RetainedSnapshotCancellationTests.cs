using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks cancellation of retained CUT/NDS admission without changing ownership of captured jobs.</summary>
public sealed class RetainedSnapshotCancellationTests
{
    private static readonly byte[] MemberBytes = [11, 12, 13];

    /// <summary>An already canceled admission reads nothing and cannot publish a listing or admit a job.</summary>
    /// <param name="isNds">Whether to exercise the Nitro route instead of CUT.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledAdmissionDoesNotReadOrPublish(bool isNds)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = BuildArchive(isNds);
        var source = new CutStreamingTestInput(data, data.Length);
        await using var input = new RetainedArchiveInput(source, InputPath(isNds), Format(isNds));
        await cancellation.CancelAsync();

        var failure = Assert.Throws<OperationCanceledException>(() => input.TryLoadListing(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.BytesRead);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.Throws<InvalidOperationException>(() => _ = input.Entries);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        await input.DisposeAsync();
        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
    }

    /// <summary>Cancellation stops a bounded capture; explicit retirement preserves and retries an original close failure.</summary>
    /// <param name="isNds">Whether to exercise the Nitro route instead of CUT.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureCancellationKeepsFailedRetirementRetryable(bool isNds)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = BuildArchive(isNds);
        var closeFailure = new IOException("Original retained source close failed.");
        var source = new CutStreamingTestInput(data, data.Length, maximumRead: 7)
        {
            AfterRead = cancellation.Cancel,
            DisposeFailure = closeFailure
        };
        await using var input = new RetainedArchiveInput(source, InputPath(isNds), Format(isNds));

        var failure = Assert.Throws<OperationCanceledException>(() => input.TryLoadListing(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.InRange(source.BytesRead, 1, data.LongLength - 1);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Throws<InvalidOperationException>(() => _ = input.Entries);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
        var capturedBytes = source.BytesRead;

        var retirementFailure = await Assert.ThrowsAsync<IOException>(() => RetireAsync(input));

        Assert.Same(closeFailure, retirementFailure);
        Assert.False(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        await input.DisposeAsync();
        Assert.True(source.Closed);
        Assert.Equal(2, source.DisposeAttempts);
        Assert.Equal(capturedBytes, source.BytesRead);
    }

    /// <summary>An admitted job remains independent of its listing token after browser retirement and token cancellation.</summary>
    /// <param name="isNds">Whether to exercise the Nitro route instead of CUT.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdmittedJobDoesNotRetainListingCancellation(bool isNds)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = BuildArchive(isNds);
        var source = new CutStreamingTestInput(data, data.Length, maximumRead: 7);
        var path = InputPath(isNds);
        var format = Format(isNds);
        await using var input = new RetainedArchiveInput(source, path, format);
        Assert.True(input.TryLoadListing(cancellation.Token));
        Assert.True(source.Closed);
        Assert.Equal(data.LongLength, source.BytesRead);
        await using var lease = input.AcquireExtractionLease();
        await cancellation.CancelAsync();
        await input.DisposeAsync();
        var output = Path.Combine(directory.Path, "output");
        var expectedCount = isNds ? 3 : 1;

        var result = ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(path, output,
            format, expectedCount, RetainedInput: lease), TestContext.Current.CancellationToken);

        Assert.Equal(expectedCount, result.ProcessedEntryCount);
        var memberPath = isNds ? Path.Combine(output, "root.bin") : Path.Combine(output, "scene.cut", "camera.cam");
        Assert.Equal(MemberBytes, await File.ReadAllBytesAsync(memberPath, TestContext.Current.CancellationToken));
        Assert.Equal(data.LongLength, source.BytesRead);
        Assert.Equal(1, source.DisposeAttempts);
        await lease.DisposeAsync();
        Assert.Equal(1, source.DisposeAttempts);
    }

    /// <summary>Uses the existing independent wire-format fixtures for the two retained capture routes.</summary>
    /// <param name="isNds">Whether to encode the small Nitro fixture instead of one opaque CUT member.</param>
    /// <returns>A complete valid original archive; the bounded stream fixture is shared between both formats.</returns>
    private static byte[] BuildArchive(bool isNds) => isNds
        ? NdsStreamingInputTests.BuildRom()
        : CutStreamingInputTests.Build((0, 0x05CA1497, MemberBytes));

    /// <summary>Selects the retained parser identity without probing or reopening a physical path.</summary>
    /// <param name="isNds">Whether to exercise the Nitro route.</param>
    /// <returns>The existing retained extraction format.</returns>
    private static ArchiveExtractionFormat Format(bool isNds) => isNds ? ArchiveExtractionFormat.Nds : ArchiveExtractionFormat.Cut;

    /// <summary>Supplies only the original naming metadata; each test owns its stream independently of this path.</summary>
    /// <param name="isNds">Whether to use the Nitro naming suffix.</param>
    /// <returns>A deliberately absent original path.</returns>
    private static string InputPath(bool isNds) => isNds ? "missing/source.nds" : "missing/scene.cut.ps2";

    /// <summary>Awaits one disposal attempt for asynchronous failure assertions without double-consuming its ValueTask.</summary>
    /// <param name="input">The same retained owner used again after a failed attempt.</param>
    /// <returns>The original ordered retirement attempt.</returns>
    private static async Task RetireAsync(RetainedArchiveInput input) => await input.DisposeAsync();
}

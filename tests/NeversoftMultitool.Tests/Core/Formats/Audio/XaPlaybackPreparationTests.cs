using Slfx77.Multitool.Core.Media;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks immutable encoded XA preparation, exact child identities and independent prepared-file ownership.</summary>
public sealed class XaPlaybackPreparationTests
{
    /// <summary>Preparation copies complete original sectors or raw groups and publishes an independently leased file.</summary>
    /// <param name="scenario">The sole parent, literal-zero parent, selected nonzero child or raw parent.</param>
    /// <param name="forwardOnly">Whether the original cursor requires a bounded encoded snapshot.</param>
    /// <returns>Completion after checking prepared-file retirement and independent lease release.</returns>
    [Theory]
    [InlineData("sole", false)]
    [InlineData("zero", false)]
    [InlineData("child", true)]
    [InlineData("raw", true)]
    public async Task EncodedProjectionPreservesExactOriginalBytesAndOwnedLifetime(string scenario, bool forwardOnly)
    {
        var token = TestContext.Current.CancellationToken;
        var (data, expected, channel) = Projection(scenario);
        var prefixed = new byte[data.Length + 17];
        prefixed.AsSpan(0, 17).Fill(0xff);
        data.CopyTo(prefixed, 17);
        using var seekable = new StrObservedStream(prefixed) { Position = 17, MaximumRead = 7 };
        using var forward = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 7, exposeLength: false);
        using var source = new WavePassThroughTestSource("original.xa", () => forwardOnly ? forward : seekable);

        await using var prepared = XaPlaybackPreparation.Prepare(source, channel, token);

        Assert.NotNull(prepared);
        Assert.Equal(".xa", Path.GetExtension(prepared.FilePath));
        Assert.Equal(expected, await File.ReadAllBytesAsync(prepared.FilePath, token));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (forwardOnly)
        {
            Assert.True(forward.Closed);
            Assert.Equal(data.Length, forward.BytesRead);
            Assert.InRange(forward.MaximumRequested, 1, 65536);
        }
        else
        {
            Assert.True(seekable.WasDisposed);
            Assert.InRange(seekable.MaximumRequest, 1, XaStreamConversionFixture.SectorBytes);
        }
        await using var lease = prepared.AcquireLease();
        await prepared.DisposeAsync();
        Assert.True(File.Exists(prepared.FilePath));
        await lease.DisposeAsync();
        Assert.False(File.Exists(prepared.FilePath));
    }

    /// <summary>An unavailable literal parent or child never silently selects another channel or creates an empty file.</summary>
    /// <param name="raw">Whether the input is raw single-stream audio without child identities.</param>
    /// <param name="channel">Null requests the parent; a number requests that exact channel identity.</param>
    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 40)]
    [InlineData(true, 2)]
    public void MissingSelectionReturnsNullAndRetiresInput(bool raw, int? channel)
    {
        using var cursor = new StrObservedStream(XaStreamConversionFixture.Create(raw ? "raw" : "multichannel"))
        {
            MaximumRead = 7
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var prepared = XaPlaybackPreparation.Prepare(source, channel, TestContext.Current.CancellationToken);

        Assert.Null(prepared);
        Assert.True(cursor.WasDisposed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during copying and original read failure remain visible while the original cursor retires.</summary>
    /// <param name="cancel">Whether copying cancels or throws the original source exception.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyInterruptionPropagatesOriginalFailureWithoutPreparedResult(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new StrObservedStream(XaStreamConversionFixture.Create("mono")) { MaximumRead = 7 };
        var expected = new IOException("Encoded XA copy failed.");
        cursor.AfterRead = () =>
        {
            if (cursor.Position % XaStreamConversionFixture.SectorBytes <= 8)
            {
                return;
            }
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                throw expected;
            }
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        Exception failure;
        if (cancel)
        {
            var canceled = Assert.Throws<OperationCanceledException>(() =>
                XaPlaybackPreparation.Prepare(source, cancellationToken: cancellation.Token));
            Assert.Equal(cancellation.Token, canceled.CancellationToken);
            failure = canceled;
        }
        else
        {
            failure = Assert.Throws<IOException>(() =>
                XaPlaybackPreparation.Prepare(source, cancellationToken: cancellation.Token));
            Assert.Same(expected, failure);
        }
        Assert.False(failure.Data.Contains("AudioSourceInput.OperationResult"));
        Assert.Null(AudioSourceInput.GetRetirement(failure));
        Assert.True(cursor.WasDisposed);
        Assert.False(source.Disposed);
    }

    /// <summary>Failed source retirement deletes the independent completed file while retaining the original cursor for retry.</summary>
    /// <returns>Completion after retrying the retained cursor owner.</returns>
    [Fact]
    public async Task SourceCloseFailureDiscardsPreparedFileButRetainsExactInput()
    {
        var expected = new IOException("Encoded XA source remains held.");
        using var cursor = new AudioRetirementTestStream(XaStreamConversionFixture.Create("mono"))
        {
            CloseFailure = expected, CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var failure = Assert.Throws<IOException>(() =>
            XaPlaybackPreparation.Prepare(source, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(expected, failure);
        Assert.Same(cursor, failure.Data["AudioSourceInput.InputRetirement"]);
        var discarded = Assert.IsType<PreparedMediaFile>(failure.Data["AudioSourceInput.OperationResult"]);
        Assert.False(File.Exists(discarded.FilePath));
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation raised while the final source cursor closes prevents publication of the completed prepared file.</summary>
    [Fact]
    public void CancellationDuringFinalCursorClosePreventsOwnershipTransfer()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new AudioRetirementTestStream(XaStreamConversionFixture.Create("mono"))
        {
            BeforeClose = cancellation.Cancel
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var failure = Assert.Throws<OperationCanceledException>(() =>
            XaPlaybackPreparation.Prepare(source, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Null(AudioSourceInput.GetRetirement(failure));
        Assert.False(source.Disposed);
    }

    /// <summary>Declares exact original selected sectors independently of the preparation scanner.</summary>
    /// <param name="scenario">The parent or child projection being prepared.</param>
    /// <returns>The original bytes, exact expected encoded bytes and requested original channel.</returns>
    private static (byte[] Data, byte[] Expected, int? Channel) Projection(string scenario)
    {
        if (scenario is "sole" or "raw")
        {
            var bytes = XaStreamConversionFixture.Create(scenario == "sole" ? "mono" : "raw");
            return (bytes, bytes, null);
        }
        if (scenario == "child")
        {
            return (XaStreamConversionFixture.Create("multichannel"),
                XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(7, 1, 0x21),
                    XaStreamConversionFixture.Audio(7, 4, 0)), 7);
        }
        Assert.Equal("zero", scenario);
        var first = XaStreamConversionFixture.Audio(0, 4, 0x43);
        var second = XaStreamConversionFixture.Audio(0, 5, 0);
        return (XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(7, 1, 0x21), first,
                XaStreamConversionFixture.Audio(5, 5, 0x65), second),
            XaStreamConversionFixture.Join(first, second), null);
    }
    /// <summary>Declared failed storage remains ahead of XA's real borrowed range, observer, cursor and source.</summary>
    /// <param name="cancel">Whether the exact original body-read failure is requested-token cancellation.</param>
    /// <returns>Completion after explicit storage-first retirement; this is declared-marker adapter coverage.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclaredPreparedFailureGatesXaInputRetirement(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        using var requested = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception primary = cancel ? new OperationCanceledException("XA body read was canceled.", requested.Token)
            : new IOException("XA body read failed.");
        storage.Attach(primary);
        Task? cancellation = null;
        using var cursor = new StrObservedStream(XaStreamConversionFixture.Create("mono")) { MaximumRead = 7 };
        cursor.AfterRead = () =>
        {
            if (cursor.Position % XaStreamConversionFixture.SectorBytes <= 8)
            {
                return;
            }
            if (cancel)
            {
                cancellation = requested.CancelAsync();
            }
            throw primary;
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);
        var actual = Record.Exception(() => XaPlaybackPreparation.Prepare(source, cancellationToken: requested.Token));
        if (cancellation is not null)
        {
            await cancellation;
        }
        Assert.Same(primary, actual);
        if (cancel)
        {
            Assert.Equal(requested.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
            Assert.True(requested.IsCancellationRequested);
        }
        Assert.Same(storage.Failure, actual!.Data[PreparedMediaFile.CleanupFailureDataKey]);
        Assert.False(actual.Data.Contains("AudioSourceInput.OperationResult"));
        Assert.False(cursor.WasDisposed);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(source));
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => owner.DisposeAsync().AsTask()));
        Assert.False(cursor.WasDisposed);
        Assert.False(source.Disposed);
        Assert.True(File.Exists(storage.ChildPath));
        storage.Unblock();
        await owner.DisposeAsync();
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.True(cursor.WasDisposed);
        Assert.True(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        await owner.DisposeAsync();
        Assert.Same(primary, actual);
    }

}

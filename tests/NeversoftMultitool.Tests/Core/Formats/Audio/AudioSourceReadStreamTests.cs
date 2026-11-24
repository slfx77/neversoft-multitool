using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks borrowed cursor delegation and original source-failure observation without a parser or temporary files.</summary>
public sealed class AudioSourceReadStreamTests
{
    /// <summary>The default observer advances only reads and does not classify its own unsupported operations as source faults.</summary>
    [Fact]
    public void DefaultForwardOnlyBehaviorPreservesCursorAndRejectsUnownedOperations()
    {
        using var source = new MemoryStream(new byte[] { 11, 22, 33, 44 }, false);
        source.Position = 1;
        using var observed = new AudioSourceReadStream(source);
        var bytes = new byte[2];

        Assert.True(observed.CanRead);
        Assert.False(observed.CanSeek);
        Assert.False(observed.CanWrite);
        Assert.Equal(2, observed.Read(bytes, 0, bytes.Length));
        Assert.Equal(new byte[] { 22, 33 }, bytes);
        Assert.Equal(3, source.Position);
        Assert.Throws<NotSupportedException>(() => observed.Length);
        Assert.Throws<NotSupportedException>(() => observed.Position);
        Assert.Throws<NotSupportedException>(() => observed.Position = 0);
        Assert.Throws<NotSupportedException>(() => observed.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => observed.Flush());
        Assert.Throws<NotSupportedException>(() => observed.SetLength(0));
        Assert.Throws<NotSupportedException>(() => observed.Write(bytes, 0, bytes.Length));
        observed.ThrowIfSourceFailed();
        observed.ThrowIfReadFailed(new IOException("An unrelated output failure."));
        Assert.Equal(3, source.Position);
        Assert.Equal(44, observed.ReadByte());
    }

    /// <summary>Opt-in seeking uses the original source geometry and position rather than an independent virtual cursor.</summary>
    [Fact]
    public void SeekOptInDelegatesLengthPositionAndSeek()
    {
        using var source = new MemoryStream(new byte[] { 10, 20, 30, 40, 50, 60 }, false);
        source.Position = 2;
        using var observed = new AudioSourceReadStream(source, allowSeek: true);

        Assert.True(observed.CanSeek);
        Assert.Equal(6, observed.Length);
        Assert.Equal(2, observed.Position);
        Assert.Equal(1, observed.Seek(-1, SeekOrigin.Current));
        Assert.Equal(1, source.Position);
        Assert.Equal(20, observed.ReadByte());
        observed.Position = 4;
        Assert.Equal(4, source.Position);
        Assert.Equal(5, observed.Seek(-1, SeekOrigin.End));
        Assert.Equal(60, observed.ReadByte());
        observed.ThrowIfSourceFailed();
    }

    /// <summary>A seek opt-in does not invent capability or query geometry on a genuinely forward-only stream.</summary>
    [Fact]
    public void SeekOptInStillRejectsForwardOnlySourceWithoutRecordingFailure()
    {
        using var source = new AudioPlaybackTestStream(8);
        using var observed = new AudioSourceReadStream(source, allowSeek: true);

        Assert.False(observed.CanSeek);
        Assert.Throws<NotSupportedException>(() => observed.Length);
        Assert.Throws<NotSupportedException>(() => observed.Position);
        Assert.Throws<NotSupportedException>(() => observed.Position = 0);
        Assert.Throws<NotSupportedException>(() => observed.Seek(0, SeekOrigin.Begin));
        observed.ThrowIfSourceFailed();
        Assert.Equal(0, source.BytesRead);
        Assert.Equal(0, observed.ReadByte());
    }

    /// <summary>A scanner may catch a source error, but the observer restores that exact exception and its original stack.</summary>
    /// <param name="asynchronous">Whether the caught read uses the asynchronous memory-based path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwallowedReadFailureIsRestoredWithOriginalIdentity(bool asynchronous)
    {
        var expected = new IOException("Original encoded source failure.");
        using var source = new WavePassThroughTestStream(new MemoryStream(new byte[] { 1, 2, 3 }, false))
        {
            ReadFailure = expected,
            FailAfterBytes = 0
        };
        using var observed = new AudioSourceReadStream(source);
        var buffer = new byte[3];
        Exception? caughtByScanner = null;
        try
        {
            if (asynchronous)
            {
                Assert.Equal(buffer.Length,
                    await observed.ReadAsync(buffer.AsMemory(), TestContext.Current.CancellationToken));
            }
            else
            {
                Assert.Equal(buffer.Length, ReadSynchronously(observed, buffer));
            }
        }
        catch (IOException error)
        {
            caughtByScanner = error;
        }

        Assert.Same(expected, caughtByScanner);
        var restored = Assert.Throws<IOException>(() => observed.ThrowIfSourceFailed());
        Assert.Same(expected, restored);
        Assert.NotNull(restored.StackTrace);
        Assert.Contains("BeforeRead", restored.StackTrace, StringComparison.Ordinal);
        Assert.Same(expected, Assert.Throws<IOException>(() => observed.ThrowIfReadFailed(expected)));
        Assert.False(source.Closed);
    }

    /// <summary>Source metadata and seek errors remain observable even when later source operations fail differently.</summary>
    /// <param name="operation">The first source geometry operation whose error the scanner catches.</param>
    [Theory]
    [InlineData("length")]
    [InlineData("position-get")]
    [InlineData("position-set")]
    [InlineData("seek")]
    public void SwallowedGeometryFailureRetainsFirstOriginalException(string operation)
    {
        var first = new IOException("Original source geometry failure.");
        using var source = new FaultingSourceStream { Failure = first };
        using var observed = new AudioSourceReadStream(source, allowSeek: true);

        Assert.Same(first, Assert.Throws<IOException>(() => RequestGeometry(observed, operation)));
        var later = new IOException("Later source geometry failure.");
        source.Failure = later;
        Assert.Same(later, Assert.Throws<IOException>(() => observed.Seek(0, SeekOrigin.Begin)));
        var restored = Assert.Throws<IOException>(() => observed.ThrowIfSourceFailed());
        Assert.Same(first, restored);
        Assert.Same(later, restored.Data["AudioSourceReadStream.FollowupFailure"]);
        Assert.NotNull(restored.StackTrace);
        Assert.Contains("ThrowIfFailed", restored.StackTrace, StringComparison.Ordinal);
    }

    /// <summary>Read and restoration failures retain distinct secondary identities without adding the original or duplicates.</summary>
    [Fact]
    public void ReadThenRestoreFailuresRetainDistinctFollowups()
    {
        var original = new IOException("Original read failure.");
        var restore = new IOException("Position restoration failed.");
        var later = new IOException("Later independent source failure.");
        using var source = new FaultingSourceStream { Failure = original };
        using var observed = new AudioSourceReadStream(source, allowSeek: true);
        Assert.Same(original, Assert.Throws<IOException>(() => observed.ReadByte()));

        source.Failure = restore;
        Assert.Same(restore, Assert.Throws<IOException>(() => observed.Position = 0));
        Assert.Same(restore, Assert.Throws<IOException>(() => observed.Seek(0, SeekOrigin.Begin)));
        source.Failure = original;
        Assert.Same(original, Assert.Throws<IOException>(() => observed.ReadByte()));
        var combined = new AggregateException(original, restore, new AggregateException(restore, later));
        source.Failure = combined;
        Assert.Same(combined, Assert.Throws<AggregateException>(() => observed.ReadByte()));

        var restored = Assert.Throws<IOException>(() => observed.ThrowIfSourceFailed());
        Assert.Same(original, restored);
        var followups = Assert.IsType<AggregateException>(restored.Data["AudioSourceReadStream.FollowupFailure"]);
        Assert.Collection(followups.InnerExceptions,
            error => Assert.Same(restore, error),
            error => Assert.Same(later, error));
    }

    /// <summary>An operation's combined cleanup or normalized cancellation exception is not replaced by a bare source error.</summary>
    /// <param name="canceled">Whether the caller supplies normalized cancellation rather than an aggregate cleanup failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombinedOperationFailureKeepsExistingWavWmaSemantics(bool canceled)
    {
        var original = new IOException("Original source failure.");
        using var source = new WavePassThroughTestStream(new MemoryStream(new byte[] { 1 }, false))
        {
            ReadFailure = original,
            FailAfterBytes = 0
        };
        using var observed = new AudioSourceReadStream(source);
        Assert.Same(original, Assert.Throws<IOException>(() => observed.ReadByte()));
        var token = new CancellationToken(true);
        Exception combined = canceled
            ? new OperationCanceledException("Copy canceled.", original, token)
            : new AggregateException(original, new IOException("Independent cleanup failure."));

        Assert.Same(combined, Assert.ThrowsAny<Exception>(() => observed.ThrowIfReadFailed(combined)));
        Assert.Same(combined, Assert.ThrowsAny<Exception>(() => observed.ThrowIfSourceFailed(combined)));
        Assert.Same(original, Assert.Throws<IOException>(() => observed.ThrowIfSourceFailed()));
        if (combined is OperationCanceledException cancellation)
        {
            Assert.Equal(token, cancellation.CancellationToken);
        }
    }

    /// <summary>Async array reads preserve bytes and caller cancellation without advancing a canceled read.</summary>
    [Fact]
    public async Task AsyncReadsPreserveBytesAndCancellationIdentity()
    {
        using var source = new MemoryStream(new byte[] { 3, 6, 9, 12 }, false);
        using var observed = new AudioSourceReadStream(source);
        var buffer = new byte[4];
#pragma warning disable CA1835 // This assertion exercises the overridden array API; the memory API is checked below.
        Assert.Equal(2, await observed.ReadAsync(buffer, 1, 2, TestContext.Current.CancellationToken));
#pragma warning restore CA1835
        Assert.Equal(new byte[] { 0, 3, 6, 0 }, buffer);
        var token = new CancellationToken(true);

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            observed.ReadAsync(buffer.AsMemory(), token).AsTask());
        Assert.Equal(token, canceled.CancellationToken);
        Assert.Equal(2, source.Position);
        Assert.Same(canceled, Assert.ThrowsAny<OperationCanceledException>(() => observed.ThrowIfSourceFailed()));
    }

    /// <summary>Neither synchronous nor asynchronous wrapper disposal closes the caller-owned source.</summary>
    /// <param name="asynchronous">Whether disposal uses the asynchronous Stream API.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalLeavesSourceOwnedByCaller(bool asynchronous)
    {
        using var source = new MemoryStream(new byte[] { 7, 8, 9 }, false);
        var observed = new AudioSourceReadStream(source, allowSeek: true);
        Assert.Equal(7, observed.ReadByte());
        if (asynchronous)
        {
            await observed.DisposeAsync();
        }
        else
        {
            DisposeSynchronously(observed);
        }

        Assert.True(source.CanRead);
        Assert.True(source.CanSeek);
        Assert.Equal(1, source.Position);
        Assert.Equal(8, source.ReadByte());
    }

    /// <summary>Exercises the synchronous read contract separately from the theory's asynchronous read branch.</summary>
    /// <param name="source">The borrowed observer under test.</param>
    /// <param name="buffer">The borrowed destination array.</param>
    /// <returns>The unchanged byte count.</returns>
    /// <remarks>The original delegated read failure propagates without a replacement exception.</remarks>
    private static int ReadSynchronously(Stream source, byte[] buffer) => source.Read(buffer, 0, buffer.Length);

    /// <summary>Exercises synchronous disposal so the theory verifies both disposal APIs preserve the borrowed source.</summary>
    /// <param name="source">The observer to dispose without closing its caller-owned input.</param>
    private static void DisposeSynchronously(Stream source) => source.Dispose();

    /// <summary>Issues the exact metadata or seek operation under test through the borrowed observer.</summary>
    /// <param name="source">The observer supplied to the synthetic scanner.</param>
    /// <param name="operation">The invariant test operation identifier.</param>
    private static void RequestGeometry(Stream source, string operation)
    {
        switch (operation)
        {
            case "length":
                _ = source.Length;
                break;
            case "position-get":
                _ = source.Position;
                break;
            case "position-set":
                source.Position = 0;
                break;
            case "seek":
                source.Seek(0, SeekOrigin.Begin);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    /// <summary>Injects original source read and geometry failures while retaining genuine seek capability.</summary>
    private sealed class FaultingSourceStream : MemoryStream
    {
        /// <summary>Gets or sets the source exception raised by the next metadata or seek operation.</summary>
        internal Exception? Failure { get; set; }

        /// <summary>Throws the configured original source failure or reads actual memory bytes.</summary>
        /// <param name="buffer">The borrowed destination span.</param>
        /// <returns>The unchanged memory-stream read count.</returns>
        public override int Read(Span<byte> buffer)
        {
            ThrowIfFailed();
            return base.Read(buffer);
        }

        /// <summary>Gets the actual source length after its independently injected failure check.</summary>
        /// <remarks>The getter throws the configured original source failure before observing the real length.</remarks>
        public override long Length
        {
            get
            {
                ThrowIfFailed();
                return base.Length;
            }
        }

        /// <summary>Gets or sets the real cursor after its independently injected failure check.</summary>
        /// <remarks>Both accessors throw the configured source failure before observing or moving the real cursor.</remarks>
        public override long Position
        {
            get
            {
                ThrowIfFailed();
                return base.Position;
            }
            set
            {
                ThrowIfFailed();
                base.Position = value;
            }
        }

        /// <summary>Throws the configured source failure or delegates actual seek behavior.</summary>
        /// <param name="offset">The requested source displacement.</param>
        /// <param name="loc">The requested reference point.</param>
        /// <returns>The resulting source position.</returns>
        public override long Seek(long offset, SeekOrigin loc)
        {
            ThrowIfFailed();
            return base.Seek(offset, loc);
        }

        /// <summary>Raises the exact caller-supplied source exception without constructing a replacement.</summary>
        /// <remarks>Keep the throw site observable when the Release runtime optimizes the surrounding accessor.</remarks>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ThrowIfFailed()
        {
            if (Failure is { } failure)
            {
                throw failure;
            }
        }
    }
}

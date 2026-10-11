using System.Text;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Exercises trigger parsing from original cursors without an eager source byte-array read.</summary>
[Collection("Script input snapshot retirement")]
public sealed class ScriptAssetParserStreamTests
{
    /// <summary>Seekable cursors parse directly and sequential cursors remain supported through a bounded seekable disk snapshot.</summary>
    /// <param name="seekable">Whether the source cursor permits the parser's offset seeks.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseTrgUsesOriginalStreamAndDisposesIt(bool seekable)
    {
        using var stream = new ScriptParserObservedStream(ScriptSourceScannerFixture.BuildTerminatorTrg(), seekable);
        var source = new ScriptParserStreamSource(stream);

        var parsed = ScriptAssetParser.ParseTrg(source, TestContext.Current.CancellationToken);

        Assert.Equal("level.trg.n64", parsed.FileName);
        Assert.Equal(255, Assert.Single(parsed.Nodes).TypeId);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.True(stream.IsDisposed);
    }

    /// <summary>A rejected TRG still closes the original stream on both direct and buffered parser paths.</summary>
    /// <param name="seekable">Whether validation reads the original stream or a buffered cursor.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseTrgFailureDisposesOriginalStream(bool seekable)
    {
        using var stream = new ScriptParserObservedStream(new byte[18], seekable);
        var source = new ScriptParserStreamSource(stream);

        Assert.Throws<InvalidDataException>(() => ScriptAssetParser.ParseTrg(source, TestContext.Current.CancellationToken));

        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.True(stream.IsDisposed);
    }
    /// <summary>Unknown-length input uses capped reads and yields the direct parser's exact serialized nodes.</summary>
    [Fact]
    public void ForwardInputUsesBoundedStagingAndRetiresTemporaryFile()
    {
        var bytes = BuildPaddedTrg();
        using var referenceStream = new MemoryStream(bytes, writable: false);
        using var referenceReader = new BinaryReader(referenceStream, Encoding.UTF8, leaveOpen: true);
        var expected = TrgFile.Parse(referenceReader, "level.trg.n64");
        using var stream = new ScriptParserObservedStream(bytes, seekable: false);
        var source = new ScriptParserStreamSource(stream);
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary.Observe;

        var actual = ScriptAssetParser.ParseTrg(source, TestContext.Current.CancellationToken);

        Assert.Equal(expected.ToJson(), actual.ToJson());
        Assert.Equal(bytes.LongLength, stream.Consumed);
        Assert.InRange(stream.MaximumRequested, 1, 64 * 1024);
        Assert.True(stream.ReadCalls > 1);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.True(stream.IsDisposed);
        temporary.AssertRetired();
    }

    /// <summary>Malformed forward input retires its successful encoded snapshot before propagating parser rejection.</summary>
    [Fact]
    public void ForwardMalformedInputRetiresTemporaryFile()
    {
        using var stream = new ScriptParserObservedStream(new byte[18], seekable: false);
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary.Observe;

        Assert.Throws<InvalidDataException>(() => ScriptAssetParser.ParseTrg(
            new ScriptParserStreamSource(stream), TestContext.Current.CancellationToken));

        Assert.True(stream.IsDisposed);
        temporary.AssertRetired();
    }

    /// <summary>Cancellation from the admitted job interrupts forward copying before it consumes the complete input.</summary>
    [Fact]
    public void ForwardCopyObservesCancellationAndRetiresTemporaryFile()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new ScriptParserObservedStream(BuildPaddedTrg(), seekable: false);
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary.Observe;
        stream.AfterRead = cancellation.Cancel;

        var error = Assert.ThrowsAny<OperationCanceledException>(() => ScriptAssetParser.ParseTrg(
            new ScriptParserStreamSource(stream), cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, stream.ReadCalls);
        Assert.Equal(64 * 1024, stream.Consumed);
        Assert.True(stream.IsDisposed);
        temporary.AssertRetired();
    }

    /// <summary>Original source failures, including foreign cancellation, retain exact exception identity after partial copying.</summary>
    /// <param name="cancelled">Whether the original source failure represents its own cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForwardReadFailureRetainsIdentityAndRetiresTemporaryFile(bool cancelled)
    {
        using var stream = new ScriptParserObservedStream(BuildPaddedTrg(), seekable: false);
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        Exception failure = cancelled ? new OperationCanceledException("Source cancelled independently.")
            : new IOException("Original trigger read failed.");
        stream.BeforeRead = () =>
        {
            temporary.Observe();
            if (stream.ReadCalls == 2)
            {
                throw failure;
            }
        };

        var actual = Record.Exception(() => ScriptAssetParser.ParseTrg(
            new ScriptParserStreamSource(stream), TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(64 * 1024, stream.Consumed);
        Assert.True(stream.IsDisposed);
        temporary.AssertRetired();
    }

    /// <summary>Already-canceled admission never acquires or disposes a caller's unopened source cursor.</summary>
    [Fact]
    public void PreCancelledParseDoesNotOpenSource()
    {
        using var stream = new ScriptParserObservedStream(BuildPaddedTrg(), seekable: false);
        var source = new ScriptParserStreamSource(stream);
        var token = new CancellationToken(canceled: true);

        var error = Assert.ThrowsAny<OperationCanceledException>(() => ScriptAssetParser.ParseTrg(source, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.OpenCount);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>QB parsing retains its entry identity through bounded seekable reads or a retired forward-input snapshot.</summary>
    /// <param name="seekable">Whether parsing can borrow the original cursor directly.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseQbUsesStreamIdentityAndRetiresItsOwnedCursor(bool seekable)
    {
        var bytes = BuildPaddedQb();
        using var stream = new ScriptParserObservedStream(bytes, seekable);
        var source = new ScriptParserStreamSource(stream, "selected.qb.ps2");
        var temporary = seekable ? null : new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary is null ? null : temporary.Observe;

        var parsed = ScriptAssetParser.ParseQb(source, TestContext.Current.CancellationToken);

        Assert.Equal("selected.qb.ps2", parsed.FileName);
        Assert.Equal(0x11223344u, Assert.Single(parsed.Items).NameChecksum);
        Assert.Equal(42, Assert.Single(parsed.Tokens, token => token.Type == QbTokenType.Integer).IntValue);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.InRange(stream.MaximumRequested, 1, 64 * 1024);
        Assert.True(stream.IsDisposed);
        if (seekable)
        {
            Assert.InRange(stream.Consumed, 1, bytes.LongLength - 1);
        }
        else
        {
            Assert.Equal(bytes.LongLength, stream.Consumed);
            temporary!.AssertRetired();
        }
    }

    /// <summary>Recognized malformed sectioned QB retires the acquired cursor and any forward snapshot before rejection.</summary>
    /// <param name="seekable">Whether validation receives the original cursor or a bounded disk snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseQbFailureDisposesOriginalStream(bool seekable)
    {
        byte[] bytes = [0, 0, 0, 0, 0, 0x10, 0, 0,
            0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C, 0x0C, 0x08,
            0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0x00];
        using var stream = new ScriptParserObservedStream(bytes, seekable);
        var source = new ScriptParserStreamSource(stream, "broken.qb.ngc");
        var temporary = seekable ? null : new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary is null ? null : temporary.Observe;

        Assert.Throws<InvalidDataException>(() => ScriptAssetParser.ParseQb(source,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.True(stream.IsDisposed);
        temporary?.AssertRetired();
    }

    /// <summary>Cancellation during QB forward copying stops the bounded snapshot and retires its original input and temporary file.</summary>
    [Fact]
    public void QbForwardCopyObservesCancellationAndRetiresTemporaryFile()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new ScriptParserObservedStream(BuildPaddedQb(), seekable: false);
        var source = new ScriptParserStreamSource(stream, "selected.qb.ps2");
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        stream.BeforeRead = temporary.Observe;
        stream.AfterRead = cancellation.Cancel;

        var error = Assert.ThrowsAny<OperationCanceledException>(() => ScriptAssetParser.ParseQb(source,
            cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, stream.ReadCalls);
        Assert.Equal(64 * 1024, stream.Consumed);
        Assert.True(stream.IsDisposed);
        Assert.Equal(0, source.ReadBytesCount);
        temporary.AssertRetired();
    }

    /// <summary>Partial QB forward copying preserves original I/O and foreign cancellation failures while retiring staging.</summary>
    /// <param name="cancelled">Whether the original source error is independent cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QbForwardReadFailureRetainsIdentityAndRetiresTemporaryFile(bool cancelled)
    {
        using var stream = new ScriptParserObservedStream(BuildPaddedQb(), seekable: false);
        var temporary = new ScriptSnapshotTemporaryFileTracker();
        Exception failure = cancelled ? new OperationCanceledException("QB source canceled independently.")
            : new IOException("Original QB read failed.");
        stream.BeforeRead = () =>
        {
            temporary.Observe();
            if (stream.ReadCalls == 2)
            {
                throw failure;
            }
        };

        var actual = Record.Exception(() => ScriptAssetParser.ParseQb(
            new ScriptParserStreamSource(stream, "selected.qb.ps2"), TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(64 * 1024, stream.Consumed);
        Assert.True(stream.IsDisposed);
        temporary.AssertRetired();
    }

    /// <summary>QB admission cancellation leaves an unopened source cursor entirely with its caller.</summary>
    [Fact]
    public void QbPreCanceledParseDoesNotOpenSource()
    {
        using var stream = new ScriptParserObservedStream(BuildPaddedQb(), seekable: false);
        var source = new ScriptParserStreamSource(stream, "selected.qb.ps2");
        var token = new CancellationToken(canceled: true);

        var error = Assert.ThrowsAny<OperationCanceledException>(() => ScriptAssetParser.ParseQb(source, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.OpenCount);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Cancellation inside direct QB reading disposes the cursor owned by the source adapter.</summary>
    [Fact]
    public void QbSeekableReadCancellationRetiresOriginalCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new ScriptParserObservedStream(BuildPaddedQb(), seekable: true, maximumRead: 3);
        var source = new ScriptParserStreamSource(stream, "selected.qb.ps2");
        stream.AfterRead = cancellation.Cancel;

        var error = Assert.ThrowsAny<OperationCanceledException>(() => ScriptAssetParser.ParseQb(source,
            cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(1, stream.ReadCalls);
        Assert.True(stream.IsDisposed);
    }

    /// <summary>Supplies one known global followed by an EOF and opaque bytes large enough to exercise bounded input behavior.</summary>
    /// <returns>A deterministic encoded QB whose global value and early EOF are asserted independently.</returns>
    private static byte[] BuildPaddedQb()
    {
        var bytes = Enumerable.Repeat((byte)0xFE, 200_003).ToArray();
        byte[] tokens = [(byte)QbTokenType.Name, 0x44, 0x33, 0x22, 0x11, (byte)QbTokenType.Equals,
            (byte)QbTokenType.Integer, 42, 0, 0, 0, (byte)QbTokenType.EndOfLine, (byte)QbTokenType.EndOfFile];
        tokens.CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>Supplies a valid original terminator plus opaque trailing bytes large enough to require multiple copy reads.</summary>
    /// <returns>A deterministic encoded fixture; its parsed meaning is checked against the unchanged direct parser.</returns>
    private static byte[] BuildPaddedTrg()
    {
        var bytes = new byte[200_003];
        ScriptSourceScannerFixture.BuildTerminatorTrg().CopyTo(bytes, 0);
        return bytes;
    }
}

using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Exercises trigger parsing from original cursors without an eager source byte-array read.</summary>
public sealed class ScriptAssetParserStreamTests
{
    /// <summary>Seekable cursors parse directly and sequential cursors remain supported through a seekable compatibility buffer.</summary>
    /// <param name="seekable">Whether the source cursor permits the parser's offset seeks.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseTrgUsesOriginalStreamAndDisposesIt(bool seekable)
    {
        using var stream = new ScriptParserObservedStream(ScriptSourceScannerFixture.BuildTerminatorTrg(), seekable);
        var source = new ScriptParserStreamSource(stream);

        var parsed = ScriptAssetParser.ParseTrg(source);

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

        Assert.Throws<InvalidDataException>(() => ScriptAssetParser.ParseTrg(source));

        Assert.Equal(1, source.OpenCount);
        Assert.Equal(0, source.ReadBytesCount);
        Assert.True(stream.IsDisposed);
    }
}

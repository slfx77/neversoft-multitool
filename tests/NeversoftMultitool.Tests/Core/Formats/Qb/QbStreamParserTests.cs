using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Checks borrowed QB cursors against known token meanings and the existing byte-array entry point.</summary>
public sealed class QbStreamParserTests
{
    private const uint ScriptChecksum = 0x01020304;
    private const uint GlobalChecksum = 0x11223344;
    private const string FileName = "selected.qb.ps2";

    /// <summary>Scalar, composite, ASCII, local-name and item values survive stream parsing without changing cursor ownership.</summary>
    [Fact]
    public void ClassicFieldsAndItemIndexRetainTheirEncodedMeaning()
    {
        var bytes = BuildClassicInput();
        using var stream = new ScriptParserObservedStream(bytes, seekable: true);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        Assert.Equal("stream_script", actual.LocalNames[ScriptChecksum]);
        Assert.Equal("stream_global", actual.LocalNames[GlobalChecksum]);
        Assert.Equal(1, actual.ScriptCount);
        Assert.Equal(1, actual.GlobalCount);
        Assert.Equal(ScriptChecksum, Assert.Single(actual.Items, item => item.Kind == QbItemKind.Script).NameChecksum);
        Assert.Equal(GlobalChecksum, Assert.Single(actual.Items, item => item.Kind == QbItemKind.Global).NameChecksum);
        Assert.Equal(-17, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Integer && token.IntValue < 0).IntValue);
        Assert.Equal(0x89ABCDEFu, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.HexInteger).HexValue);
        Assert.Equal(int.MinValue, BitConverter.SingleToInt32Bits(
            Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Float).FloatValue));
        var vector = Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Vector);
        Assert.Equal((1f, -2f, 3.5f), (vector.FloatX, vector.FloatY, vector.FloatZ));
        var pair = Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Pair);
        Assert.Equal((4.25f, -5.5f), (pair.FloatX, pair.FloatY));
        Assert.Equal(-12, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Jump).JumpOffset);
        Assert.Equal("A?B", Assert.Single(actual.Tokens, token => token.Type == QbTokenType.String).StringValue);
        Assert.Equal("local", Assert.Single(actual.Tokens, token => token.Type == QbTokenType.LocalString).StringValue);
        Assert.Equal([(3, -9), (7, 11)], Assert.Single(actual.Tokens,
            token => token.Type == QbTokenType.KeywordRandom).RandomItems!.Select(item => ((int)item.Weight, item.JumpOffset)));
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Short source reads and an already-positioned cursor preserve input-relative offsets and the original token graph.</summary>
    /// <param name="maximumRead">Maximum bytes returned by one original source read.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void ShortReadsAtNonzeroOriginPreserveRelativeOffsets(int maximumRead)
    {
        var bytes = BuildClassicInput();
        byte[] prefixed = [.. Enumerable.Repeat((byte)0xFE, 23), .. bytes];
        using var stream = new ScriptParserObservedStream(prefixed, seekable: true, maximumRead) { Position = 23 };

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        Assert.Equal(0, actual.Tokens[0].Offset);
        Assert.True(stream.ReadCalls > 2);
        Assert.Equal(prefixed.Length, stream.Position);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Cross-window scalars, weighted random operands, null searches and long ASCII values retain every payload byte.</summary>
    [Fact]
    public void WindowBoundariesPreserveCompositeAndLongStringValues()
    {
        using var encoded = new MemoryStream();
        using (var writer = new BinaryWriter(encoded, Encoding.ASCII, leaveOpen: true))
        {
            WritePadding(writer, 65_533);
            writer.Write((byte)QbTokenType.Name);
            writer.Write(GlobalChecksum);
            WritePadding(writer, 131_067);
            WriteRandom(writer);
            WritePadding(writer, 196_095);
            WriteChecksumName(writer, ScriptChecksum, new string('n', 512));
            writer.Write((byte)QbTokenType.String);
            writer.Write(75_003u);
            writer.Write(Enumerable.Repeat((byte)'z', 75_001).ToArray());
            writer.Write((byte)0x80);
            writer.Write((byte)0);
            writer.Write((byte)QbTokenType.EndOfFile);
        }
        var bytes = encoded.ToArray();
        using var stream = new ScriptParserObservedStream(bytes, seekable: true, maximumRead: 4_093);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        Assert.Equal(65_533, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Name).Offset);
        Assert.Equal([(3, -9), (7, 11)], Assert.Single(actual.Tokens,
            token => token.Type == QbTokenType.KeywordRandom).RandomItems!.Select(item => ((int)item.Weight, item.JumpOffset)));
        Assert.Equal(new string('n', 512), actual.LocalNames[ScriptChecksum]);
        Assert.Equal(new string('z', 75_001) + "?", Assert.Single(actual.Tokens,
            token => token.Type == QbTokenType.String).StringValue);
        Assert.InRange(stream.MaximumRequested, 1, 64 * 1024);
        Assert.True(stream.ReadCalls > 16);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>The existing checksum-name policy accepts 512 characters and resynchronizes a 513-character name.</summary>
    /// <param name="characters">Number of ASCII characters before the terminating zero.</param>
    [Theory]
    [InlineData(512)]
    [InlineData(513)]
    public void ChecksumNameLimitRetainsExistingAcceptance(int characters)
    {
        using var encoded = new MemoryStream();
        using (var writer = new BinaryWriter(encoded, Encoding.ASCII, leaveOpen: true))
        {
            WriteChecksumName(writer, 0xFAFBFCFD, new string('n', characters));
            writer.Write((byte)QbTokenType.EndOfFile);
        }
        var bytes = encoded.ToArray();
        using var stream = new ScriptParserObservedStream(bytes, seekable: true, maximumRead: 3);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        if (characters == 512)
        {
            Assert.Equal(new string('n', 512), actual.LocalNames[0xFAFBFCFD]);
            Assert.Equal(512, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.ChecksumName).StringValue!.Length);
        }
        else
        {
            Assert.Empty(actual.LocalNames);
            Assert.DoesNotContain(actual.Tokens, token => token.Type == QbTokenType.ChecksumName);
        }
    }

    /// <summary>Incomplete fixed and variable token operands stop at the same complete-token boundary as byte parsing.</summary>
    /// <param name="tokenType">Tail token whose required operand is incomplete.</param>
    /// <param name="payloadSize">Bytes of its operand retained before encoded EOF.</param>
    [Theory]
    [InlineData(QbTokenType.Name, 3)]
    [InlineData(QbTokenType.Integer, 3)]
    [InlineData(QbTokenType.Vector, 11)]
    [InlineData(QbTokenType.String, 3)]
    [InlineData(QbTokenType.KeywordRandom, 15)]
    public void TruncatedTokenRetainsPreviouslyCompletedTokens(QbTokenType tokenType, int payloadSize)
    {
        byte[] bytes = [(byte)QbTokenType.Integer, 77, 0, 0, 0, (byte)tokenType,
            .. Enumerable.Repeat((byte)0xFE, payloadSize)];
        if (tokenType == QbTokenType.KeywordRandom)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), 2);
        }
        using var stream = new ScriptParserObservedStream(bytes, seekable: true, maximumRead: 2);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        Assert.Equal(77, Assert.Single(actual.Tokens).IntValue);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Invalid string and random counts preserve legacy resynchronization instead of allocating their declared payload.</summary>
    /// <param name="tokenType">Variable token whose length or count is rejected.</param>
    /// <param name="value">Original malformed operand value.</param>
    [Theory]
    [InlineData(QbTokenType.String, 0u)]
    [InlineData(QbTokenType.String, 100_001u)]
    [InlineData(QbTokenType.KeywordRandom, 0u)]
    [InlineData(QbTokenType.KeywordRandom, 10_001u)]
    public void CorruptedVariableCountPreservesResynchronization(QbTokenType tokenType, uint value)
    {
        byte[] bytes = [(byte)QbTokenType.Integer, 77, 0, 0, 0, (byte)tokenType, 0, 0, 0, 0, 0xFE, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), value);
        using var stream = new ScriptParserObservedStream(bytes, seekable: true, maximumRead: 2);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
        Assert.Equal(77, actual.Tokens[0].IntValue);
        Assert.DoesNotContain(actual.Tokens, token => token.Type == tokenType && token.Offset == 5);
    }

    /// <summary>Sectioned input retains the existing parser's value and declared-extent rejection through short borrowed reads.</summary>
    /// <param name="malformed">Whether the header falsely declares bytes beyond the captured source extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectionedFallbackRetainsValuesAndMalformedFailure(bool malformed)
    {
        byte[] bytes = [0, 0, 0, 0, 48, 0, 0, 0,
            0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C, 0x0C, 0x08,
            0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0x00,
            0, 0x04, 0x1A, 0, 0x11, 0x11, 0x11, 0x11, 0, 0, 0, 0,
            0x33, 0x33, 0x33, 0x33, 0, 0, 0, 0];
        if (malformed)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 4_096);
        }
        using var stream = new ScriptParserObservedStream(bytes, seekable: true, maximumRead: 3);
        if (malformed)
        {
            var expected = Assert.Throws<InvalidDataException>(() => QbFile.Parse(bytes, FileName));
            var actual = Assert.Throws<InvalidDataException>(() => QbFile.Parse(stream, FileName,
                TestContext.Current.CancellationToken));
            Assert.Equal(expected.Message, actual.Message);
        }
        else
        {
            var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);
            AssertEquivalent(QbFile.Parse(bytes, FileName), actual);
            Assert.Equal(0x33333333u, Assert.Single(actual.Tokens,
                token => token.Type == QbTokenType.HexInteger).HexValue);
        }
        Assert.False(stream.IsDisposed);
        Assert.InRange(stream.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>Already-canceled parsing never reads or retires a borrowed cursor.</summary>
    [Fact]
    public void PreCanceledParseDoesNotReadOrDisposeCursor()
    {
        using var stream = new ScriptParserObservedStream(BuildClassicInput(), seekable: true);
        var token = new CancellationToken(canceled: true);

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => QbFile.Parse(stream, FileName, token));

        Assert.Equal(token, failure.CancellationToken);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Cancellation observed during an original read retains the admitted token and caller-owned cursor.</summary>
    [Fact]
    public void CancellationDuringReadPreservesTokenAndBorrowedOwnership()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new ScriptParserObservedStream(BuildClassicInput(), seekable: true, maximumRead: 2);
        stream.AfterRead = cancellation.Cancel;

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => QbFile.Parse(stream, FileName, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(stream.IsDisposed);
        Assert.Equal(1, stream.ReadCalls);
    }

    /// <summary>A source read exception propagates as the exact original object without retiring a borrowed cursor.</summary>
    [Fact]
    public void OriginalReadFailurePreservesIdentityAndBorrowedOwnership()
    {
        using var stream = new ScriptParserObservedStream(BuildClassicInput(), seekable: true);
        var failure = new IOException("Original QB source read failure.");
        stream.BeforeRead = () => throw failure;

        var actual = Assert.Throws<IOException>(() => QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(stream.IsDisposed);
        Assert.Equal(1, stream.ReadCalls);
    }

    /// <summary>Compares every exposed token payload, local-name entry and item boundary as well as decompiled text.</summary>
    /// <param name="expected">Document produced by the existing byte-array parser.</param>
    /// <param name="actual">Document produced through the borrowed stream parser.</param>
    private static void AssertEquivalent(QbFile expected, QbFile actual)
    {
        Assert.Equal(expected.FileName, actual.FileName);
        Assert.Equal(JsonSerializer.Serialize(expected.Tokens), JsonSerializer.Serialize(actual.Tokens));
        for (var index = 0; index < expected.Tokens.Count; index++)
        {
            Assert.Equal(expected.Tokens[index].RandomItems, actual.Tokens[index].RandomItems);
        }
        Assert.Equal(expected.LocalNames.OrderBy(item => item.Key), actual.LocalNames.OrderBy(item => item.Key));
        Assert.Equal(JsonSerializer.Serialize(expected.Items), JsonSerializer.Serialize(actual.Items));
        Assert.Equal(QbDecompiler.Decompile(expected), QbDecompiler.Decompile(actual));
    }

    /// <summary>Encodes one named script, one named global and representative operands with independently asserted values.</summary>
    /// <returns>Classic little-endian QB bytes including its terminating EOF token.</returns>
    private static byte[] BuildClassicInput()
    {
        using var encoded = new MemoryStream();
        using (var writer = new BinaryWriter(encoded, Encoding.ASCII, leaveOpen: true))
        {
            WriteChecksumName(writer, ScriptChecksum, "stream_script");
            WriteChecksumName(writer, GlobalChecksum, "stream_global");
            writer.Write((byte)QbTokenType.KeywordScript);
            writer.Write((byte)QbTokenType.Name);
            writer.Write(ScriptChecksum);
            writer.Write((byte)QbTokenType.EndOfLine);
            writer.Write((byte)QbTokenType.Integer);
            writer.Write(-17);
            writer.Write((byte)QbTokenType.HexInteger);
            writer.Write(0x89ABCDEFu);
            writer.Write((byte)QbTokenType.Float);
            writer.Write(int.MinValue);
            writer.Write((byte)QbTokenType.Vector);
            writer.Write(1f);
            writer.Write(-2f);
            writer.Write(3.5f);
            writer.Write((byte)QbTokenType.Pair);
            writer.Write(4.25f);
            writer.Write(-5.5f);
            writer.Write((byte)QbTokenType.Jump);
            writer.Write(-12);
            writer.Write((byte)QbTokenType.String);
            writer.Write(5u);
            writer.Write(new byte[] { (byte)'A', 0x80, (byte)'B', 0, 0 });
            writer.Write((byte)QbTokenType.LocalString);
            writer.Write(6u);
            writer.Write("local\0"u8);
            WriteRandom(writer);
            writer.Write((byte)QbTokenType.KeywordEndScript);
            writer.Write((byte)QbTokenType.EndOfLine);
            writer.Write((byte)QbTokenType.Name);
            writer.Write(GlobalChecksum);
            writer.Write((byte)QbTokenType.Equals);
            writer.Write((byte)QbTokenType.Integer);
            writer.Write(42);
            writer.Write((byte)QbTokenType.EndOfLine);
            writer.Write((byte)QbTokenType.EndOfFile);
        }
        return encoded.ToArray();
    }

    /// <summary>Encodes a local name with the original null-terminated ASCII representation.</summary>
    /// <param name="writer">Borrowed encoded-fixture writer.</param>
    /// <param name="checksum">Name identity independent of global name dictionaries.</param>
    /// <param name="name">ASCII name including neither its terminator nor a length prefix.</param>
    private static void WriteChecksumName(BinaryWriter writer, uint checksum, string name)
    {
        writer.Write((byte)QbTokenType.ChecksumName);
        writer.Write(checksum);
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
    }

    /// <summary>Encodes a two-entry weighted choice whose weights and signed offsets are checked separately.</summary>
    /// <param name="writer">Borrowed encoded-fixture writer.</param>
    private static void WriteRandom(BinaryWriter writer)
    {
        writer.Write((byte)QbTokenType.KeywordRandom);
        writer.Write(2u);
        writer.Write((ushort)3);
        writer.Write((ushort)7);
        writer.Write(-9);
        writer.Write(11);
    }

    /// <summary>Pads to an absolute fixture offset using bytes that the existing tokenizer skips as unknown tokens.</summary>
    /// <param name="writer">Borrowed encoded-fixture writer.</param>
    /// <param name="position">Required next-token offset within the fixture.</param>
    private static void WritePadding(BinaryWriter writer, int position)
    {
        writer.Write(Enumerable.Repeat((byte)0xFE, position - (int)writer.BaseStream.Position).ToArray());
    }
}

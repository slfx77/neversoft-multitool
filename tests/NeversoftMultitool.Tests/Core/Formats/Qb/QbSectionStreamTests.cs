using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Qualifies sectioned QB source parsing against independent values, source boundaries and bounded encoded storage.</summary>
public sealed class QbSectionStreamTests
{
    private const string FileName = "source.qb";
    private static readonly byte[] Signature =
    [
        0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C, 0x0C, 0x08,
        0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0x00
    ];

    /// <summary>Both info encodings and byte orders preserve independently authored scalar bits, identity, offsets and indexing.</summary>
    /// <param name="newEncoding">Whether the independently authored section kind uses the newer info values.</param>
    /// <param name="bigEndian">Whether encoded words are stored most-significant byte first.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ScalarSectionsPreserveKnownFieldsAndOffsets(bool newEncoding, bool bigEndian)
    {
        var bytes = BuildScalars(newEncoding, bigEndian);
        using var stream = new QbSectionTestStream(bytes, bytes.Length, maximumRead: 3);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertScalarDocument(actual);
        Assert.Equal(stream.Length, stream.Position);
        Assert.False(stream.IsDisposed);
        Assert.InRange(stream.MaximumRequested, 1, 65536);
    }

    /// <summary>Captured source origin and short reads preserve relative token offsets while complete trailing bytes remain validation-only.</summary>
    /// <param name="maximumRead">Original short-read ceiling.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void NonzeroOriginRetainsDocumentAndCompleteCursorEnd(int maximumRead)
    {
        var bytes = BuildScalars(false, false);
        using var stream = new QbSectionTestStream(bytes, 151, origin: 23, maximumRead);

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        AssertScalarDocument(actual);
        Assert.Equal(174, stream.Position);
        Assert.Equal(108, actual.Tokens[^1].Offset);
        Assert.True(stream.BytesRead >= 151);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Latin1 values and byte terminators cross encoded windows without changing the existing StringW interpretation.</summary>
    /// <param name="wideKind">Whether the section carries the currently byte-oriented StringW kind.</param>
    /// <param name="bigEndian">Whether its section words use big-endian encoding.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CrossWindowStringRetainsLatin1AndTerminator(bool wideKind, bool bigEndian)
    {
        const int characters = 65489;
        const int terminator = 48 + characters;
        const int declared = 65540;
        var prefix = CreateHeader(48, declared, bigEndian);
        WriteWord(prefix, 28, wideKind ? 0x00200400u : 0x00030400u, bigEndian);
        WriteWord(prefix, 32, 0x11111111, bigEndian);
        WriteWord(prefix, 40, 48, bigEndian);
        using var stream = new QbSectionTestStream(prefix, declared + 31, maximumRead: 4093)
        {
            GeneratedByte = position => position < terminator ? (byte)0xE9 : (byte)0
        };

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        var text = Assert.Single(actual.Tokens, token => token.Type == QbTokenType.String);
        Assert.Equal(new string('\u00E9', characters), text.StringValue);
        Assert.Equal(48, text.Offset);
        Assert.Equal(declared, actual.Tokens[^1].Offset);
        Assert.Equal(1, actual.GlobalCount);
        Assert.Equal(stream.Length, stream.Position);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>A terminator outside the declared extent and alignment past that extent retain the original rejection.</summary>
    /// <param name="declared">Exclusive section parse limit.</param>
    /// <param name="expected">Independent retained diagnostic.</param>
    [Theory]
    [InlineData(48, "Sectioned-QB access at 0x30 for 0x1 bytes exceeds parse limit 0x30")]
    [InlineData(49, "Unterminated string at 0x30 before parse limit 0x31")]
    [InlineData(50, "Section at 0x1C ends at 0x34, beyond parse limit 0x32")]
    public void DeclaredBoundaryCannotBorrowTrailingTerminator(int declared, string expected)
    {
        var prefix = CreateHeader(48, declared, false);
        WriteWord(prefix, 28, 0x00030400, false);
        WriteWord(prefix, 32, 0x11111111, false);
        WriteWord(prefix, 40, 48, false);
        using var stream = new QbSectionTestStream(prefix, 52, maximumRead: 2)
        {
            GeneratedByte = position => position == 48 ? (byte)'A' : (byte)0
        };

        var failure = Assert.Throws<InvalidDataException>(() => QbFile.Parse(stream, FileName,
            TestContext.Current.CancellationToken));

        Assert.Equal(expected, failure.Message);
        Assert.Equal(52, stream.Position);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Failed end-position restoration remains an independent diagnostic behind the original malformed-section failure.</summary>
    [Fact]
    public void ParseFailureKeepsOriginalWhenRestoringEndFails()
    {
        var prefix = CreateHeader(48, 48, false);
        WriteWord(prefix, 28, 0x00030400, false);
        WriteWord(prefix, 32, 0x11111111, false);
        WriteWord(prefix, 40, 48, false);
        var original = new IOException("Original QB cursor cannot restore its captured end.");
        using var stream = new QbSectionTestStream(prefix, 52, maximumRead: 3)
        {
            GeneratedByte = position => position == 48 ? (byte)'A' : (byte)0,
            EndPositionFailure = original
        };

        var failure = Assert.Throws<InvalidDataException>(() => QbFile.Parse(stream, FileName,
            TestContext.Current.CancellationToken));

        Assert.Equal("Sectioned-QB access at 0x30 for 0x1 bytes exceeds parse limit 0x30", failure.Message);
        Assert.Same(original, failure.Data["QbFile.SectionedPositionRestoreFailure"]);
        Assert.True(stream.BytesRead >= 52);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>A large complete encoded extent is validated without allocating an input-sized copy for its tiny recognized document.</summary>
    [Fact]
    public void LargeIgnoredExtentUsesBoundedEncodedStorage()
    {
        var prefix = CreateHeader(48, 48, false);
        WriteWord(prefix, 28, 0x00010400, false);
        WriteWord(prefix, 32, 0x11111111, false);
        WriteWord(prefix, 40, unchecked((uint)-17), false);
        for (var warmup = 0; warmup < 2; warmup++)
        {
            using var small = new QbSectionTestStream(prefix, 48);
            _ = QbFile.Parse(small, FileName, TestContext.Current.CancellationToken);
        }
        using var stream = new QbSectionTestStream(prefix, 16L * 1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var actual = QbFile.Parse(stream, FileName, TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(allocated, 0, 2L * 1024 * 1024);
        Assert.Equal(-17, Assert.Single(actual.Tokens, token => token.Type == QbTokenType.Integer).IntValue);
        Assert.Equal(48, actual.Tokens[^1].Offset);
        Assert.Equal(1, actual.GlobalCount);
        Assert.True(stream.BytesRead >= 16L * 1024 * 1024);
        Assert.InRange(stream.MaximumRequested, 1, 65536);
        Assert.Equal(stream.Length, stream.Position);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Recognized documents cannot bypass failures or cancellation in the original complete trailing-byte validation.</summary>
    /// <param name="cancel">Whether the original read cancels instead of raising its existing I/O failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoredTrailingReadPreservesOriginalFailureAndBorrowedCursor(bool cancel)
    {
        var prefix = BuildScalars(false, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new QbSectionTestStream(prefix, 256 * 1024);
        var original = new IOException("Original sectioned QB trailing input failed.");
        stream.AfterRead = () =>
        {
            if (stream.Position <= 65536)
            {
                return;
            }
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                throw original;
            }
        };

        var failure = Assert.ThrowsAny<Exception>(() => QbFile.Parse(stream, FileName, cancellation.Token));

        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
        }
        else
        {
            Assert.Same(original, failure);
        }
        Assert.InRange(stream.Position, 65537, stream.Length - 1);
        Assert.False(stream.IsDisposed);
    }

    /// <summary>Checks concrete independently encoded scalar values and their synthesized top-level item identity.</summary>
    /// <param name="document">Actual original-source document.</param>
    private static void AssertScalarDocument(QbFile document)
    {
        Assert.Equal(FileName, document.FileName);
        Assert.Equal(0, document.ScriptCount);
        Assert.Equal(4, document.GlobalCount);
        Assert.Empty(document.LocalNames);
        Assert.Equal(17, document.Tokens.Count);
        Assert.Equal([0x11111111u, 0x22222222u, 0x33333333u, 0x44444444u],
            document.Items.Select(item => item.NameChecksum));
        Assert.Equal([0, 4, 8, 12], document.Items.Select(item => item.StartTokenIndex));
        var integer = Assert.Single(document.Tokens, token => token.Type == QbTokenType.Integer);
        Assert.Equal(-17, integer.IntValue);
        Assert.Equal(40, integer.Offset);
        var real = Assert.Single(document.Tokens, token => token.Type == QbTokenType.Float);
        Assert.Equal(int.MinValue, BitConverter.SingleToInt32Bits(real.FloatValue));
        Assert.Equal(60, real.Offset);
        var key = Assert.Single(document.Tokens, token => token.Offset == 80);
        Assert.Equal(QbTokenType.Name, key.Type);
        Assert.Equal(0xABCDEF01u, key.NameChecksum);
        var pointer = Assert.Single(document.Tokens, token => token.Type == QbTokenType.HexInteger);
        Assert.Equal(0x55667788u, pointer.HexValue);
        Assert.Equal(100, pointer.Offset);
        Assert.Equal(QbTokenType.EndOfFile, document.Tokens[^1].Type);
        Assert.Equal(108, document.Tokens[^1].Offset);
    }

    /// <summary>Authors four scalar sections using known on-disk old or new info words.</summary>
    /// <param name="newEncoding">Chooses the independently documented new kind words.</param>
    /// <param name="bigEndian">Chooses the on-disk word order.</param>
    /// <returns>One tiny complete sectioned document with integer, signed-zero float, QB key and language-pointer values.</returns>
    private static byte[] BuildScalars(bool newEncoding, bool bigEndian)
    {
        var data = CreateHeader(108, 108, bigEndian);
        uint[] kinds = newEncoding ? [0x00200100, 0x00200200, 0x00200D00, 0x00201B00]
            : [0x00010400, 0x00020400, 0x000D0400, 0x001A0400];
        uint[] values = [unchecked((uint)-17), 0x80000000, 0xABCDEF01, 0x55667788];
        for (var index = 0; index < kinds.Length; index++)
        {
            var offset = 28 + index * 20;
            WriteWord(data, offset, kinds[index], bigEndian);
            WriteWord(data, offset + 4, (uint)(index + 1) * 0x11111111, bigEndian);
            WriteWord(data, offset + 12, values[index], bigEndian);
        }
        return data;
    }

    /// <summary>Authors the fixed recognized signature and exclusive declared parse extent in a small prefix.</summary>
    /// <param name="prefixLength">Number of explicitly stored encoded bytes.</param>
    /// <param name="declaredSize">Exclusive parse limit independent of complete generated extent.</param>
    /// <param name="bigEndian">Word order of the declared size.</param>
    /// <returns>The fixed header and zero-filled section prefix.</returns>
    private static byte[] CreateHeader(int prefixLength, int declaredSize, bool bigEndian)
    {
        var data = new byte[prefixLength];
        WriteWord(data, 4, (uint)declaredSize, bigEndian);
        Signature.CopyTo(data, 8);
        return data;
    }

    /// <summary>Stores one independently authored word without using the production parser's encoding helpers.</summary>
    /// <param name="data">Borrowed tiny encoded prefix.</param>
    /// <param name="offset">Relative on-disk word position.</param>
    /// <param name="value">Exact encoded bits.</param>
    /// <param name="bigEndian">Whether the most-significant byte is first.</param>
    private static void WriteWord(byte[] data, int offset, uint value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        }
    }
}

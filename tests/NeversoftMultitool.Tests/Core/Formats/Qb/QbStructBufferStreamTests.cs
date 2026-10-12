using System.Text;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Checks borrowed stream transport against the preserved serialized-struct span grammar.</summary>
public sealed class QbStructBufferStreamTests
{
    /// <summary>Preserves every supported scalar width and Latin-1 mapping across short original reads.</summary>
    [Fact]
    public void ScalarAndStringValuesMatchSpanWithShortReads()
    {
        var label = new string('\u00E9', 3077) + "\u00FF";
        var encoded = Buffer(
            (byte)1, 1u, -123,
            (byte)2, 2u, 1.25f,
            (byte)3, 3u, "\u00E9\u00FF",
            (byte)4, 4u, label,
            (byte)5, 5u, 2.5f, -3f,
            (byte)6, 6u, 4f, 5f, 6f,
            (byte)13, 7u, 0xCAFEBABEu,
            (byte)14, 8u, (byte)0xFE,
            (byte)15, 9u, (short)-1234,
            (byte)16, 10u, (byte)254,
            (byte)17, 11u, (ushort)60000,
            (byte)18, 12u,
            (byte)19, 13u,
            (byte)3, 14u, "",
            (byte)0);
        using var input = new QbSectionTestStream(encoded, encoded.Length, origin: 19, maximumRead: 3);

        var actual = QbStructBuffer.Parse(input);

        AssertComponentsEqual(QbStructBuffer.Parse(encoded), actual);
        Assert.Equal(14, actual.Count);
        Assert.Equal(-123, actual[0].Value);
        Assert.Equal(label, actual[3].Value);
        Assert.Equal(new[] { 2.5f, -3f }, Assert.IsType<float[]>(actual[4].Value));
        float[] expectedVector = [4f, 5f, 6f];
        Assert.Equal(expectedVector, Assert.IsType<float[]>(actual[5].Value));
        Assert.True(actual[6].IsNameValue);
        Assert.Equal(-2, actual[7].Value);
        Assert.Equal(-1234, actual[8].Value);
        Assert.Equal(60000, actual[10].Value);
        Assert.Equal(string.Empty, actual[13].Value);
        Assert.Equal(input.Length, input.Position);
        Assert.False(input.IsDisposed);
        Assert.InRange(input.MaximumRequested, 1, 1024);
    }

    /// <summary>Preserves array element types, nested values and zero-count handling through the common grammar.</summary>
    [Fact]
    public void ArraysAndNestedValuesMatchSpanWithOneByteReads()
    {
        var encoded = Buffer(
            (byte)12, 1u, (byte)1, (ushort)2, 17, -18,
            (byte)12, 2u, (byte)13, (ushort)2, 0xFFFFFFFFu, 1u,
            (byte)12, 3u, (byte)2, (ushort)2, 0.25f, -0.5f,
            (byte)12, 4u, (byte)3, (ushort)2, "", "\u00FF",
            (byte)12, 5u, (byte)4, (ushort)1, "localized",
            (byte)12, 6u, (byte)5, (ushort)2, 1f, 2f, 3f, 4f,
            (byte)12, 7u, (byte)6, (ushort)1, 5f, 6f, 7f,
            (byte)12, 8u, (byte)10, (ushort)2,
            (byte)13, 11u, 0xDEAD0001u, (byte)0,
            (byte)1, 12u, 9, (byte)0,
            (byte)12, 9u, (byte)12, (ushort)2,
            (byte)0, (ushort)0,
            (byte)1, (ushort)2, 23, 24,
            (byte)12, 10u, (byte)0, (ushort)0,
            (byte)12, 11u, (byte)7, (ushort)0,
            (byte)0);
        using var input = new QbSectionTestStream(encoded, encoded.Length, maximumRead: 1);

        var actual = QbStructBuffer.Parse(input);

        AssertComponentsEqual(QbStructBuffer.Parse(encoded), actual);
        Assert.Equal(11, actual.Count);
        var structures = Assert.IsType<QbStructBuffer.Array>(actual[7].Value);
        Assert.Equal(2, structures.Elements.Count);
        var first = Assert.IsType<List<QbStructBuffer.Component>>(structures.Elements[0]);
        Assert.Equal(0xDEAD0001u, Assert.Single(first).Value);
        var nested = Assert.IsType<QbStructBuffer.Array>(actual[8].Value);
        Assert.Empty(Assert.IsType<QbStructBuffer.Array>(nested.Elements[0]).Elements);
        Assert.Equal(new object?[] { 23, 24 }, Assert.IsType<QbStructBuffer.Array>(nested.Elements[1]).Elements);
        Assert.Empty(Assert.IsType<QbStructBuffer.Array>(actual[10].Value).Elements);
        Assert.Equal(input.Length, input.Position);
        Assert.False(input.IsDisposed);
    }

    /// <summary>Scalar transport never requests storage larger than the vector's original twelve-byte width.</summary>
    [Fact]
    public void ScalarTransportUsesOnlyFixedScratch()
    {
        var encoded = Buffer((byte)6, 1u, 1f, 2f, 3f, (byte)1, 2u, 0x12345678, (byte)0);
        using var input = new QbSectionTestStream(encoded, encoded.Length, maximumRead: 2);

        AssertComponentsEqual(QbStructBuffer.Parse(encoded), QbStructBuffer.Parse(input));

        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequested, 1, 12);
    }

    /// <summary>Every prefix of a compact mixed fixture reports the span parser's original truncation error.</summary>
    [Fact]
    public void TruncatedHeadersValuesStringsAndArraysMatchSpanErrors()
    {
        var complete = Buffer(
            (byte)1, 1u, 42,
            (byte)3, 2u, "abc",
            (byte)12, 3u, (byte)6, (ushort)1, 1f, 2f, 3f,
            (byte)10, 4u, (byte)13, 5u, 0x12345678u, (byte)0,
            (byte)0);
        for (var length = 0; length < complete.Length; length++)
        {
            var encoded = complete[..length];
            using var input = new QbSectionTestStream(encoded, encoded.Length, origin: 7, maximumRead: 2);
            var expected = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(encoded));

            var actual = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(input));

            Assert.Equal(expected.Message, actual.Message);
            Assert.False(input.IsDisposed);
        }
    }

    /// <summary>Compression-table names, unknown symbols and exact-EOF violations preserve error priority and offsets.</summary>
    /// <param name="encoded">Independently authored invalid wire bytes.</param>
    [Theory]
    [InlineData(new byte[] { 0x8D })]
    [InlineData(new byte[] { 0x4D, 0, 0 })]
    [InlineData(new byte[] { 7, 1, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 12, 1, 0, 0, 0, 0, 1, 0, 0 })]
    [InlineData(new byte[] { 12, 1, 0, 0, 0, 7, 1, 0, 0 })]
    [InlineData(new byte[] { 0, 255 })]
    public void InvalidSymbolAndExactEndErrorsMatchSpan(byte[] encoded)
    {
        using var input = new QbSectionTestStream(encoded, encoded.Length, origin: 11, maximumRead: 1);
        var expected = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(encoded));

        var actual = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(input));

        Assert.Equal(expected.Message, actual.Message);
        Assert.False(input.IsDisposed);
    }

    /// <summary>The stream path permits exactly the original sixty-four nested structures.</summary>
    [Fact]
    public void MaximumNestingMatchesSpan()
    {
        var encoded = NestedStructures(64);
        using var input = new QbSectionTestStream(encoded, encoded.Length, maximumRead: 2);

        AssertComponentsEqual(QbStructBuffer.Parse(encoded), QbStructBuffer.Parse(input));

        Assert.Equal(input.Length, input.Position);
    }

    /// <summary>The stream path rejects deeper nesting with the unchanged bounded-recursion diagnostic.</summary>
    [Fact]
    public void ExcessiveNestingMatchesSpanError()
    {
        var encoded = NestedStructures(65);
        using var input = new QbSectionTestStream(encoded, encoded.Length, maximumRead: 2);
        var expected = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(encoded));

        var actual = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(input));

        Assert.Equal(expected.Message, actual.Message);
        Assert.False(input.IsDisposed);
    }

    /// <summary>Exact-end checks neither buffer nor read a large trailing extent after the root terminator.</summary>
    [Fact]
    public void TrailingExtentDoesNotTriggerPayloadRead()
    {
        using var input = new QbSectionTestStream([0], 16L * 1024 * 1024, maximumRead: 1);

        var failure = Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(input));

        Assert.Equal("16777215 trailing bytes after struct", failure.Message);
        Assert.Equal(1, input.BytesRead);
        Assert.Equal(1, input.MaximumRequested);
        Assert.False(input.IsDisposed);
    }

    /// <summary>Original source failures remain the same I/O instance and never retire the borrowed stream.</summary>
    [Fact]
    public void SourceFailureIsNotTranslatedOrDisposed()
    {
        var encoded = Buffer((byte)1, 1u, 42, (byte)0);
        var failure = new IOException("original source failure");
        using var input = new QbSectionTestStream(encoded, encoded.Length, maximumRead: 1)
        {
            AfterRead = () => throw failure
        };

        var actual = Assert.Throws<IOException>(() => QbStructBuffer.Parse(input));

        Assert.Same(failure, actual);
        Assert.False(input.IsDisposed);
    }

    /// <summary>Invalid borrowed inputs fail admission without taking ownership.</summary>
    [Fact]
    public void InvalidStreamAdmissionDoesNotChangeCallerPosition()
    {
        Assert.Throws<ArgumentNullException>(() => QbStructBuffer.Parse((Stream)null!));
        using var input = new MemoryStream([0]);
        input.Position = 2;

        var actual = Assert.Throws<ArgumentException>(() => QbStructBuffer.Parse(input));

        Assert.Equal("stream", actual.ParamName);
        Assert.Equal(2, input.Position);
        Assert.True(input.CanRead);
    }

    /// <summary>Writes explicit wire primitives independently of either parser transport.</summary>
    /// <param name="parts">Ordered type bytes, checksums, fixed-width values and null-terminated strings.</param>
    /// <returns>The tiny encoded fixture.</returns>
    private static byte[] Buffer(params object[] parts)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var part in parts)
        {
            switch (part)
            {
                case byte value: writer.Write(value); break;
                case short value: writer.Write(value); break;
                case ushort value: writer.Write(value); break;
                case int value: writer.Write(value); break;
                case uint value: writer.Write(value); break;
                case float value: writer.Write(value); break;
                case string value:
                    writer.Write(Encoding.Latin1.GetBytes(value));
                    writer.Write((byte)0);
                    break;
                default: throw new InvalidOperationException("Unsupported fixture primitive.");
            }
        }
        return stream.ToArray();
    }

    /// <summary>Produces an explicit chain of nested component headers and NONE terminators.</summary>
    /// <param name="depth">Number of nested structures.</param>
    /// <returns>The independently encoded nesting fixture.</returns>
    private static byte[] NestedStructures(int depth)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var index = 0; index < depth; index++)
        {
            writer.Write((byte)10);
            writer.Write((uint)index);
        }
        for (var index = 0; index <= depth; index++)
        {
            writer.Write((byte)0);
        }
        return stream.ToArray();
    }

    /// <summary>Compares decoded component identities and typed values without serializing or flattening the AST.</summary>
    /// <param name="expected">Result from the existing span entry point.</param>
    /// <param name="actual">Result from the borrowed stream entry point.</param>
    private static void AssertComponentsEqual(List<QbStructBuffer.Component> expected,
        List<QbStructBuffer.Component> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].NameChecksum, actual[index].NameChecksum);
            Assert.Equal(expected[index].IsNameValue, actual[index].IsNameValue);
            AssertValueEqual(expected[index].Value, actual[index].Value);
        }
    }

    /// <summary>Recursively checks structures, arrays and float tuples while preserving the exact scalar types.</summary>
    /// <param name="expected">Decoded span value.</param>
    /// <param name="actual">Decoded stream value.</param>
    private static void AssertValueEqual(object? expected, object? actual)
    {
        switch (expected)
        {
            case List<QbStructBuffer.Component> components:
                AssertComponentsEqual(components, Assert.IsType<List<QbStructBuffer.Component>>(actual));
                break;
            case QbStructBuffer.Array array:
                var actualArray = Assert.IsType<QbStructBuffer.Array>(actual);
                Assert.Equal(array.ElementType, actualArray.ElementType);
                Assert.Equal(array.Elements.Count, actualArray.Elements.Count);
                for (var index = 0; index < array.Elements.Count; index++)
                {
                    AssertValueEqual(array.Elements[index], actualArray.Elements[index]);
                }
                break;
            case float[] tuple:
                Assert.Equal(tuple, Assert.IsType<float[]>(actual));
                break;
            default:
                Assert.Equal(expected?.GetType(), actual?.GetType());
                Assert.Equal(expected, actual);
                break;
        }
    }
}

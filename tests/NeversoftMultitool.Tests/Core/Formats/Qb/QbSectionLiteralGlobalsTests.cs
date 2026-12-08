// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbSectionLiteralGlobalsTests
{
    private static readonly byte[] Signature =
    [
        0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C, 0x0C, 0x08,
        0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0x00
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiteralGlobalsKeepNativeScalarsAndEmptyStructsAcrossUnrelatedCompiledScripts(bool bigEndian)
    {
        // Original Z_MPSR1 bytecode prefix: the unsupported 4B operand contains bytes which
        // the full tokenizer's resynchronization can mistake for an inline struct token.
        var body = Convert.FromHexString("0116AA8C43D04B191C000016AB534AF4071699213F940124");
        var data = Header(128 + ((body.Length + 3) & ~3) + 20, bigEndian);
        Section(data, 28, bigEndian ? 0x00200100u : 0x00010400u, 1, unchecked((uint)-7), bigEndian);
        Section(data, 48, bigEndian ? 0x00200200u : 0x00020400u, 2, 0x3FE00000, bigEndian);
        Section(data, 68, bigEndian ? 0x00200A00u : 0x000A0400u, 3, 88, bigEndian);
        Put(data, 88, bigEndian ? 0x100u : 0x10000u, bigEndian);
        Section(data, 96, bigEndian ? 0x00200700u : 0x00070400u, 4, 116, bigEndian);
        Put(data, 120, (uint)body.Length, bigEndian);
        Put(data, 124, (uint)body.Length, bigEndian);
        body.CopyTo(data, 128);
        Section(data, data.Length - 20, bigEndian ? 0x00200100u : 0x00010400u, 5, 123, bigEndian);

        var tokens = QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(data));
        Assert.Equal([-7, 123], tokens.Where(t => t.Type == QbTokenType.Integer).Select(t => t.IntValue));
        Assert.Equal(1.75f, Assert.Single(tokens, t => t.Type == QbTokenType.Float).FloatValue);
        Assert.Single(tokens, t => t.Type == QbTokenType.StartStruct);
        Assert.Single(tokens, t => t.Type == QbTokenType.EndStruct);
        Assert.DoesNotContain(tokens, t => t.Type is QbTokenType.KeywordScript or QbTokenType.KeywordEndScript);
        Assert.Equal(data.Length, tokens[^1].Offset);
        Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlineFunctionsAreOmittedWithoutLosingFollowingLiteralFields(bool bigEndian)
    {
        var data = Header(92, bigEndian);
        Section(data, 28, bigEndian ? 0x00200A00u : 0x000A0400u, 1, 48, bigEndian);
        Put(data, 48, bigEndian ? 0x100u : 0x10000u, bigEndian);
        Put(data, 52, 56, bigEndian);
        Put(data, 56, bigEndian ? 0x00870004u : 0x00040F00u, bigEndian);
        Put(data, 60, 2, bigEndian);
        Put(data, 64, 72, bigEndian);
        Put(data, 68, 76, bigEndian);
        data[72] = 0x4A; // Unsupported function body is not a literal field.
        Put(data, 76, bigEndian ? 0x00810000u : 0x00000300u, bigEndian);
        Put(data, 80, 3, bigEndian);
        Put(data, 84, 42, bigEndian);

        var tokens = QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(data));
        Assert.Equal(42, Assert.Single(tokens, t => t.Type == QbTokenType.Integer).IntValue);
        Assert.Equal([1u, 3u], tokens.Where(t => t.Type == QbTokenType.Name).Select(t => t.NameChecksum));
        Assert.DoesNotContain(tokens, t => t.Type == QbTokenType.KeywordScript);
        Assert.Throws<InvalidDataException>(() => QbSectionParser.ParseToTokens(data));
    }

    [Fact]
    public void SkippedScriptCannotBorrowBytesBeyondItsDeclaredOwner()
    {
        var data = Header(64, true);
        Section(data, 28, 0x00200700, 1, 48, true);
        Put(data, 52, 100, true);
        Put(data, 56, 8, true); // Only four bytes remain after the script header.
        var error = Assert.Throws<InvalidDataException>(() =>
            QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(data)));
        Assert.Contains("parse limit", error.Message);
    }

    private static byte[] Header(int length, bool bigEndian)
    {
        var data = new byte[length];
        Put(data, 4, (uint)length, bigEndian);
        Signature.CopyTo(data, 8);
        return data;
    }

    private static void Section(byte[] data, int offset, uint kind, uint key, uint value, bool bigEndian)
    {
        Put(data, offset, kind, bigEndian);
        Put(data, offset + 4, key, bigEndian);
        Put(data, offset + 12, value, bigEndian);
    }

    private static void Put(byte[] data, int offset, uint value, bool bigEndian)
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

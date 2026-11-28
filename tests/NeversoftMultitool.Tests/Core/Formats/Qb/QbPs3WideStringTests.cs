// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbPs3WideStringTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ps3StringWUsesCodeUnitsAndAdvancesToTheFollowingSection(bool streamInput)
    {
        var value = new string('A', 255) + "\U0001F6F9\u0100Z";
        var payload = Encoding.BigEndianUnicode.GetBytes(value + "\0");
        var next = (48 + payload.Length + 3) & ~3;
        var bytes = Document(next + 20);
        payload.CopyTo(bytes, 48);
        Word(bytes, next, 0x00200100);
        Word(bytes, next + 4, 2);
        Word(bytes, next + 12, 42);
        using var stream = new QbSectionTestStream(bytes, bytes.Length, maximumRead: 3);

        var document = streamInput
            ? QbFile.Parse(stream, "test.qb.ps3", TestContext.Current.CancellationToken)
            : QbFile.Parse(bytes, "test.sqb.PS3");

        var text = Assert.Single(document.Tokens, token => token.Type == QbTokenType.String);
        Assert.Equal(value, text.StringValue);
        Assert.Equal(48, text.Offset);
        Assert.Equal(42, Assert.Single(document.Tokens, token => token.Type == QbTokenType.Integer).IntValue);
        Assert.Equal(bytes.Length, document.Tokens[^1].Offset);
    }

    [Theory]
    [InlineData(0x00200400u, "test.qb.ngc")]
    [InlineData(0x00200300u, "test.qb.ps3")]
    public void OtherStringEncodingsRemainByteOriented(uint kind, string source)
    {
        var bytes = Document(52);
        Word(bytes, 28, kind);
        bytes[48] = 0xE9;
        Assert.Equal("é", Assert.Single(QbFile.Parse(bytes, source).Tokens,
            token => token.Type == QbTokenType.String).StringValue);
    }

    [Fact]
    public void APartialTerminatorAtTheDeclaredEndIsRejected()
    {
        var bytes = Document(56);
        Word(bytes, 4, 51);
        bytes[49] = (byte)'A';
        Assert.Throws<InvalidDataException>(() => QbFile.Parse(bytes, "truncated.qb.ps3"));
    }

    [Fact]
    public void InlineStructCannotUseFollowingOpcodesAsItsStringTerminator()
    {
        var body = InlineString();
        var cancellationToken = TestContext.Current.CancellationToken;
        var tokens = QbFile.TokenizeScriptBody(body, true, true, ps3WideStrings: true, cancellationToken);
        Assert.Equal("X", Assert.Single(tokens, token => token.Type == QbTokenType.String).StringValue);
        Assert.Equal(QbTokenType.KeywordEndScript, tokens[^1].Type);

        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), 26);
        Assert.Throws<InvalidDataException>(() =>
            QbFile.TokenizeScriptBody(body, true, true, ps3WideStrings: true, cancellationToken));
    }

    [Fact]
    public void NestedScriptUsesTheOriginalCancellationToken()
    {
        var canceled = new CancellationToken(canceled: true);
        var failure = Assert.Throws<OperationCanceledException>(() =>
            QbFile.TokenizeScriptBody(InlineString(), true, true, ps3WideStrings: true, cancellationToken: canceled));
        Assert.Equal(canceled, failure.CancellationToken);
    }

    [CorpusFact]
    public void OriginalProject8RosterRetainsNamesAndTonysAppearance()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Game builds unavailable.");
        var path = Path.Combine(builds, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "PAK", "qb.pak", "skater_profile.qb.ps3");
        Assert.SkipWhen(!File.Exists(path), "Original Project 8 PS3 skater profile unavailable.");
        using var stream = File.OpenRead(path);
        var token = TestContext.Current.CancellationToken;
        var script = new Thps3ProQb(QbFile.Parse(stream, Path.GetFileName(path), token), token);
        var roster = script.RequireGlobal("master_skater_list").Elements().ToArray();

        Assert.Equal(32, roster.Length);
        Assert.Equal("Tony Hawk", roster[2].Require("display_name").Text);
        Assert.Equal(0xD32209F9u, roster[2].Require("name").Key);
        Assert.Equal(0x8BA13468u, roster[2].Require("default_appearance").Key);
        Assert.Equal("Lyn-z Adams Hawkins", roster[3].Require("display_name").Text);
    }

    private static byte[] Document(int size)
    {
        var bytes = new byte[size];
        Convert.FromHexString("1C0802041004080C0C0802041402040C10100C00").CopyTo(bytes, 8);
        Word(bytes, 4, (uint)size);
        Word(bytes, 28, 0x00200400);
        Word(bytes, 32, 1);
        Word(bytes, 40, 48);
        return bytes;
    }

    private static byte[] InlineString()
    {
        var bytes = new byte[33];
        bytes[0] = 0x4A;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), 28);
        Word(bytes, 4, 0x00000100);
        Word(bytes, 8, 8);
        Word(bytes, 12, 0x00840000);
        Word(bytes, 16, 1);
        Word(bytes, 20, 24);
        bytes[29] = (byte)'X';
        bytes[32] = (byte)QbTokenType.KeywordEndScript;
        return bytes;
    }

    private static void Word(byte[] bytes, int at, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
}

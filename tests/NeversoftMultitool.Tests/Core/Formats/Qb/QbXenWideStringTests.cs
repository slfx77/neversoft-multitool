// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbXenWideStringTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QualifiedXboxOwnerReadsWideValuesWithoutChangingSourceIdentity(bool streamInput)
    {
        const string name = "skater_profile.qb.xen";
        var value = new string('A', 255) + "\U0001F6F9\u0100Z";
        var bytes = Document(Encoding.BigEndianUnicode.GetBytes(value + "\0"));
        using var stream = new QbSectionTestStream(bytes, bytes.Length, origin: 7, maximumRead: 3);
        var document = streamInput
            ? QbFile.Parse(stream, name, TestContext.Current.CancellationToken, QbDialect.Standard, sectionedWideStrings: true)
            : QbFile.Parse(bytes, name, QbDialect.Standard, sectionedWideStrings: true);

        Assert.Equal(name, document.FileName);
        Assert.Equal(value, Assert.Single(document.Tokens, token => token.Type == QbTokenType.String).StringValue);
        Assert.Equal(42, Assert.Single(document.Tokens, token => token.Type == QbTokenType.Integer).IntValue);
        Assert.Equal(bytes.Length, document.Tokens[^1].Offset);
        Assert.False(stream.IsDisposed);
        if (streamInput)
        {
            Assert.Equal(stream.Length, stream.Position);
        }
    }

    [Theory]
    [InlineData("original.qb.xen")]
    [InlineData("original.sqb.xen")]
    public void XboxSuffixAloneDoesNotChangeOlderNarrowStringW(string name)
    {
        var bytes = Document(Encoding.Latin1.GetBytes("Unassigned\0"));
        var document = QbFile.Parse(bytes, name);

        Assert.Equal("Unassigned", Assert.Single(document.Tokens, token => token.Type == QbTokenType.String).StringValue);
        Assert.Equal(42, Assert.Single(document.Tokens, token => token.Type == QbTokenType.Integer).IntValue);
    }

    [Fact]
    public void ExplicitWideReadsPreserveCancellationAndBorrowedOwnership()
    {
        var bytes = Document(Encoding.BigEndianUnicode.GetBytes("Unassigned\0"));
        using var stream = new QbSectionTestStream(bytes, bytes.Length);
        var canceled = new CancellationToken(canceled: true);

        var failure = Assert.Throws<OperationCanceledException>(() =>
            QbFile.Parse(stream, "original.qb.xen", canceled, QbDialect.Standard, sectionedWideStrings: true));

        Assert.Equal(canceled, failure.CancellationToken);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.IsDisposed);
    }

    [Fact]
    public void OriginalProject8XboxRosterUsesWideStringsAndKeepsItsOwnName()
    {
        var path = Original("Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
            "DATA", "COMPRESSED", "PAK", "qb.pak", "skater_profile.qb.xen");
        using var stream = File.OpenRead(path);
        var token = TestContext.Current.CancellationToken;
        var document = QbFile.Parse(stream, Path.GetFileName(path), token, QbDialect.Standard, sectionedWideStrings: true);
        var script = new Thps3ProQb(document, token);
        var roster = script.RequireGlobal("master_skater_list").Elements().ToArray();

        Assert.Equal("skater_profile.qb.xen", document.FileName);
        Assert.Equal(32, roster.Length);
        Assert.Equal("Tony Hawk", roster[2].Require("display_name").Text);
        Assert.Equal(0xD32209F9u, roster[2].Require("name").Key);
        Assert.Equal(0x8BA13468u, roster[2].Require("default_appearance").Key);
        Assert.Equal("Lyn-z Adams Hawkins", roster[3].Require("display_name").Text);
        Assert.Contains(document.Tokens, item => item.Type == QbTokenType.String && item.Offset == 0x94
            && item.StringValue == "Unassigned");
    }

    [Fact]
    public void OriginalThawXboxNarrowStringWRemainsReadableThroughOrdinaryParser()
    {
        var path = Original("Tony Hawk's American Wasteland (2005-10-29, X360 - Final)",
            "Compressed", "Pak", "qb.pak", "scripts", "game", "skater", "skater_profile.qb.xen");
        using var stream = File.OpenRead(path);
        var document = QbFile.Parse(stream, Path.GetFileName(path), TestContext.Current.CancellationToken);

        Assert.Contains(document.Tokens, item => item.Type == QbTokenType.String && item.Offset == 0xE38
            && item.StringValue == "Unassigned");
        Assert.Equal(stream.Length, document.Tokens[^1].Offset);
    }

    private string Original(string title, params string[] segments)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable.");
        var path = Path.Combine([paths.SampleBuildsDir!, title, .. segments]);
        Assert.SkipWhen(!File.Exists(path), "Original Xbox QB fixture unavailable.");
        return path;
    }

    private static byte[] Document(byte[] payload)
    {
        var next = (48 + payload.Length + 3) & ~3;
        var bytes = new byte[next + 20];
        Convert.FromHexString("1C0802041004080C0C0802041402040C10100C00").CopyTo(bytes, 8);
        Word(bytes, 4, (uint)bytes.Length);
        Word(bytes, 28, 0x00200400);
        Word(bytes, 32, 1);
        Word(bytes, 40, 48);
        payload.CopyTo(bytes, 48);
        Word(bytes, next, 0x00200100);
        Word(bytes, next + 4, 2);
        Word(bytes, next + 12, 42);
        return bytes;
    }

    private static void Word(byte[] bytes, int at, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
}

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbFastBranchTokenValidationTests(TestPaths paths)
{
    [Theory]
    [InlineData(0x47, 0)]
    [InlineData(0x47, 1)]
    [InlineData(0x48, 0)]
    [InlineData(0x48, 1)]
    [InlineData(0x49, 0)]
    [InlineData(0x49, 1)]
    public void TokenizeScriptBody_TruncatedFastOpcodeReturnsAccumulatedPrefix(
        byte opcode,
        int operandBytes)
    {
        var body = new byte[2 + operandBytes];
        body[0] = (byte)QbTokenType.EndOfLine;
        body[1] = opcode;

        var tokens = QbFile.TokenizeScriptBody(body, false, false);

        Assert.Collection(tokens, token => Assert.Equal(QbTokenType.EndOfLine, token.Type));
        Assert.Collection(QbFile.Parse(body, "menu.qb", QbDialect.Thug2Menu).Tokens,
            token => Assert.Equal(QbTokenType.EndOfLine, token.Type));
    }

    [Fact]
    public void TokenizeScriptBody_CompleteFastOpcodesPreserveStructuralTokensAndContinuation()
    {
        byte[] body =
        [
            0x47, 0x34, 0x00,
            0x48, 0x00, 0x56,
            0x49, 0xBC, 0x00,
            (byte)QbTokenType.EndOfFile
        ];

        QbTokenType[] expected = [QbTokenType.KeywordIf, QbTokenType.KeywordElse, QbTokenType.EndOfFile];
        using var stream = new MemoryStream(body);

        Assert.Equal(expected, QbFile.TokenizeScriptBody(body, false, false).Select(static token => token.Type));
        Assert.Equal(expected, QbFile.Parse(body, "menu.qb", QbDialect.Thug2Menu).Tokens.Select(static token => token.Type));
        Assert.Equal(expected, QbFile.Parse(stream, "menu.qb", TestContext.Current.CancellationToken, QbDialect.Thug2Menu)
            .Tokens.Select(static token => token.Type));
        Assert.DoesNotContain(QbFile.Parse(body).Tokens, token => token.Type == QbTokenType.KeywordIf);
    }

    [Theory]
    [InlineData("gamemenu_pause.qb", "create_mp_pause_menu")]
    [InlineData("gamemenu_options.qb", "create_display_menu")]
    public void Parse_RetailThug2MenuReachesLaterScriptInBothEntryPoints(string fileName, string laterScript)
    {
        const string build = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path is null, $"Retail THUG2 PC {fileName} is unavailable.");

        var fromFile = QbFile.Parse(path!);
        using var stream = File.OpenRead(path!);
        var fromStream = QbFile.Parse(stream, fileName, TestContext.Current.CancellationToken);
        Assert.Equal(QbDialect.Thug2Menu, fromFile.Dialect);
        Assert.Equal(QbDialect.Thug2Menu, fromStream.Dialect);
        Assert.Contains(fromStream.Items, item => item is { Kind: QbItemKind.Script } && item.Name == laterScript);
        Assert.Equal(fromFile.Items.Select(item => item.NameChecksum), fromStream.Items.Select(item => item.NameChecksum));
    }
}

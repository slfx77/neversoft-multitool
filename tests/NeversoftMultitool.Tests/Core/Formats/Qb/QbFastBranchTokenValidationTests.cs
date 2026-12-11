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

    [Theory]
    [InlineData("roundbarmenu.qb", 12)]
    [InlineData("thememenu.qb", 44)]
    [InlineData("gamemenu.qb", 41)]
    [InlineData("gamemenu_helpers.qb", 75)]
    public void Parse_RetailThug2MenuBuildersRecoverAtTheRealEndOfFile(string fileName, int scriptCount)
    {
        const string build = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
        var path = Path.Combine(paths.SampleBuildsDir ?? "", build, "Installed", "Tony Hawk's Underground 2",
            "Game", "Data", "scripts", "game", "menu", fileName);
        Assert.SkipWhen(!File.Exists(path), $"Retail THUG2 PC {fileName} is unavailable.");

        var fromFile = QbFile.Parse(path);
        using var stream = File.OpenRead(path);
        var fromStream = QbFile.Parse(stream, fileName, TestContext.Current.CancellationToken);

        Assert.Equal(QbDialect.Thug2Menu, fromFile.Dialect);
        Assert.Equal(QbDialect.Thug2Menu, fromStream.Dialect);
        Assert.Equal(scriptCount, fromFile.ScriptCount);
        Assert.Equal(scriptCount, fromStream.ScriptCount);
        Assert.Equal(scriptCount, fromStream.Tokens.Count(token => token.Type == QbTokenType.KeywordEndScript));
        Assert.Equal(QbTokenType.EndOfFile, fromStream.Tokens[^1].Type);
        Assert.Equal(stream.Length - 1, fromStream.Tokens[^1].Offset);
        Assert.Equal(fromFile.Items.Select(item => item.NameChecksum), fromStream.Items.Select(item => item.NameChecksum));
    }

    [Fact]
    public void Parse_RetailUndergroundGameMenuKeepsTheCompleteStandardDialect()
    {
        const string build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
        var path = Path.Combine(paths.SampleBuildsDir ?? "", build, "SKATE5", "Scripts", "game", "menu", "gamemenu.qb");
        Assert.SkipWhen(!File.Exists(path), "Retail Underground PS2 gamemenu.qb is unavailable.");

        using var stream = File.OpenRead(path);
        var file = QbFile.Parse(stream, "gamemenu.qb", TestContext.Current.CancellationToken);

        Assert.Equal(QbDialect.Standard, file.Dialect);
        Assert.Equal(276, file.ScriptCount);
        Assert.Equal(QbTokenType.EndOfFile, file.Tokens[^1].Type);
        Assert.Equal(stream.Length - 1, file.Tokens[^1].Offset);
    }

    [Fact]
    public void Parse_IncompleteMenuBuilderKeepsTheStandardResult()
    {
        byte[] body =
        [
            (byte)QbTokenType.KeywordScript, (byte)QbTokenType.Name, 1, 0, 0, 0,
            0x47, 0, 0,
            (byte)QbTokenType.EndOfFile
        ];

        var original = QbFile.Parse(body, "other.qb");
        var menu = QbFile.Parse(body, "roundbarmenu.qb");

        Assert.Equal(QbDialect.Standard, menu.Dialect);
        Assert.Equal(original.Tokens.Select(token => token.Type), menu.Tokens.Select(token => token.Type));
    }
}

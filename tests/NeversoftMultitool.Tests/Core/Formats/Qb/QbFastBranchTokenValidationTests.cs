using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbFastBranchTokenValidationTests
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
        Assert.Collection(QbFile.Parse(body).Tokens,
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
        Assert.Equal(expected, QbFile.Parse(body).Tokens.Select(static token => token.Type));
        Assert.Equal(expected, QbFile.Parse(stream).Tokens.Select(static token => token.Type));
    }
}

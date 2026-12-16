// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbScriptWriterTests
{
    [Fact]
    public void EveryLineStandsUnderTheBlockItBelongsTo()
    {
        const string Text = """
                            anims = [
                            	{ name = "a.ska" speed = 2 }
                            	{
                            		name = "b.ska"
                            	}
                            ]
                            script idle
                            	begin
                            		if NOT <flag>
                            			wait 10 frames
                            		else
                            			switch <type>
                            			case dog
                            				return
                            			default
                            				break
                            			endswitch
                            		endif
                            	repeat
                            endscript
                            script run
                            endscript
                            """;

        Assert.Equal(Text.ReplaceLineEndings(), Write(QbSource.Bytes(Text)), ignoreCase: true);
    }

    [Fact]
    public void ChoicesReadAsTheGamesOwnScriptsWriteThem()
    {
        // A number, then a group of lines, then a choice in a choice.
        byte[] inner = QbSource.Random(QbTokenType.KeywordRandomPermute, (1, Number(7)), (1, Number(8)));
        byte[] script =
        [
            (byte)QbTokenType.KeywordScript, (byte)QbTokenType.EndOfLine,
            (byte)QbTokenType.KeywordReturn, .. QbSource.Random(QbTokenType.KeywordRandom, (1, Number(5)), (3, Number(6))), Line,
            .. QbSource.Random(QbTokenType.KeywordRandomNoRepeat, (1, [.. Number(1), Line]), (1, [.. Number(2), Line])), Line,
            (byte)QbTokenType.KeywordReturn, .. QbSource.Random(QbTokenType.KeywordRandom2, (1, inner), (1, Number(9))), Line,
            (byte)QbTokenType.KeywordEndScript, 0
        ];

        Assert.Equal("""
                     script
                     	return Random(@ 5 @*3 6)
                     	RandomNoRepeat(@ 1
                     		@ 2
                     	)
                     	return Random2(@ RandomPermute(@ 7 @ 8) @ 9)
                     endscript
                     """.ReplaceLineEndings(), Write(script));
    }

    [Fact]
    public void AnOperatorWithoutReadableChoicesShowsHowManyItHas()
    {
        // The second distance leads into the middle of a token.
        var choices = QbSource.Random(QbTokenType.KeywordRandom, (1, Number(5)), (1, Number(6)));
        choices[13]++;

        Assert.Equal("return Random(2) 5 6 wait", Write(
            [(byte)QbTokenType.KeywordReturn, .. choices, .. QbSource.Bytes("wait")[..^1]]), ignoreCase: true);
    }

    private const byte Line = (byte)QbTokenType.EndOfLine;

    private static string Write(byte[] script) => QbDecompiler.Decompile(QbFile.Parse(script, "test.qb")).TrimEnd();

    private static byte[] Number(byte value) => [(byte)QbTokenType.Integer, value, 0, 0, 0];
}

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
        byte[] inner = Random(QbTokenType.KeywordRandomPermute, (1, Number(7)), (1, Number(8)));
        byte[] script =
        [
            (byte)QbTokenType.KeywordScript, (byte)QbTokenType.EndOfLine,
            (byte)QbTokenType.KeywordReturn, .. Random(QbTokenType.KeywordRandom, (1, Number(5)), (3, Number(6))), Line,
            .. Random(QbTokenType.KeywordRandomNoRepeat, (1, [.. Number(1), Line]), (1, [.. Number(2), Line])), Line,
            (byte)QbTokenType.KeywordReturn, .. Random(QbTokenType.KeywordRandom2, (1, inner), (1, Number(9))), Line,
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
        var choices = Random(QbTokenType.KeywordRandom, (1, Number(5)), (1, Number(6)));
        choices[13]++;

        Assert.Equal("return Random(2) 5 6 wait", Write(
            [(byte)QbTokenType.KeywordReturn, .. choices, .. QbSource.Bytes("wait")[..^1]]), ignoreCase: true);
    }

    private const byte Line = (byte)QbTokenType.EndOfLine;

    private static string Write(byte[] script) => QbDecompiler.Decompile(QbFile.Parse(script, "test.qb")).TrimEnd();

    private static byte[] Number(byte value) => [(byte)QbTokenType.Integer, value, 0, 0, 0];

    private static byte[] Random(QbTokenType word, params (ushort Weight, byte[] Tokens)[] choices)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)word);
        writer.Write(choices.Length);
        foreach (var (weight, _) in choices)
        {
            writer.Write(weight);
        }

        // Every choice but the last is followed by a jump to the end.
        const int JumpSize = 5;
        var start = sizeof(int) * choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            writer.Write(start - sizeof(int) * (i + 1));
            start += choices[i].Tokens.Length + JumpSize;
        }

        var end = start - JumpSize;
        var position = sizeof(int) * choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            writer.Write(choices[i].Tokens);
            position += choices[i].Tokens.Length + JumpSize;
            if (i < choices.Length - 1)
            {
                writer.Write((byte)QbTokenType.Jump);
                writer.Write(end - position);
            }
        }

        writer.Flush();
        return stream.ToArray();
    }
}

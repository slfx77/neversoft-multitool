// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Running the small scripts that games keep beside their data.</summary>
public sealed class QbScriptRunnerTests
{
    [Fact]
    public void AConditionChoosesItsBranch() => Assert.Equal(["2", "3"], Run("""
        script main kind = tall
        if ChecksumEquals a = <kind b = short
        say n = 1
        else
        say n = 2
        endif
        if GotParam kind
        if NOT GotParam other
        say n = 3
        endif
        endif
        endscript
        """));

    [Fact]
    public void AChoiceWithoutItsCaseTakesTheDefault() => Assert.Equal(["7", "9"], Run("""
        script main
        pick v = tall
        pick v = odd
        endscript
        script pick
        switch <v
        case short
        say n = 6
        case tall
        say n = 7
        default
        say n = 9
        endswitch
        endscript
        """));

    [Fact]
    public void ALoopCountsAndCanStopEarly() => Assert.Equal(["1", "2"], Run("""
        script main
        <i = 1
        begin
        say n = <i
        <i = ( <i + 1 )
        if ( <i = 3 )
        break
        endif
        repeat 10
        endscript
        """));

    /// <summary>A call hands over only what it names. Without a value of its own, a parameter falls back to the script's default.</summary>
    [Fact]
    public void ACallFallsBackToTheDefaults() => Assert.Equal(["5", "8", "5", "4"], Run("""
        script main n = 4
        tell
        tell n = 8
        tell n = <missing
        tell <...>
        endscript
        script tell n = 5
        if GotParam quiet
        return
        endif
        say n = <n
        endscript
        """));

    [Fact]
    public void ANameCanBePutTogether() => Assert.Equal([QbChecksum.HashLower("part3").ToString(), QbChecksum.HashLower("part3_l").ToString()],
        Run("""
        script main
        FormatText ChecksumName = whole "Part%n" n = 3
        say n = <whole
        AppendSuffixToChecksum Base = <whole SuffixString = "_L"
        say n = <appended_id
        endscript
        """));

    [Fact]
    public void AnUnknownCommandStopsTheRun()
    {
        var error = Assert.Throws<InvalidDataException>(() => Run("""
            script main
            fly
            endscript
            """));
        Assert.Contains("is not known", error.Message, StringComparison.Ordinal);
    }

    private static List<string> Run(string text)
    {
        var source = QbSource.Read(text);
        var said = new List<string>();
        var runner = new QbScriptRunner(name => source.Function(name) is { } body ? source.Lines(body) : null, new HashSet<uint>(),
            (command, arguments, _) =>
            {
                if (command != QbChecksum.HashLower("say"))
                {
                    return null;
                }

                said.Add(arguments.Value("n")?.ToString() ?? "nothing");
                return true;
            });
        runner.Run(source.Lines(source.Function(QbChecksum.HashLower("main"))!.Value));
        return said;
    }
}

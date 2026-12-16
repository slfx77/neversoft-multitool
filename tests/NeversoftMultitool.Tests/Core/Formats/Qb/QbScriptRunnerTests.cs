// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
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

    [Fact]
    public void ALoopReadsItsCountAfterTheFirstTurn() => Assert.Equal(["1", "1", "1", "2", "2"], Run("""
        script main
        begin
        say n = 1
        <turns = 3
        repeat <turns
        begin
        say n = 2
        repeat turns RandomRange (2,2)
        endscript
        """));

    [Fact]
    public void ALoopWithoutACountEndsOnlyInItself() => Assert.Equal(["0", "1", "2", "3"], Run("""
        script main
        <i = 0
        begin
        say n = <i
        if ( <i = 3 )
        stop
        endif
        <i = ( <i + 1 )
        repeat
        say n = 99
        endscript
        """));

    [Fact]
    public void FieldsAndItemsAreReadOutOfAValue() => Assert.Equal(["7", "20", "5", "3"], Run("""
        house = { door = { size = 5 } }
        shared = { n = 3 }
        script main
        <box = { lid = { size = 7 } }
        say n = ( <box . lid . size )
        <list = [ 10 20 ]
        say n = ( <list [ 1 ] )
        say n = ( house . door . size )
        say shared
        endscript
        """));

    [Fact]
    public void WhatAScriptReturnsGoesToTheCaller() => Assert.Equal(["6"], Run("""
        script main
        give
        say n = <n
        endscript
        script give
        return n = 6
        endscript
        """));

    [Fact]
    public void ACommandForAnotherObjectDoesNothingAndAnswersNo() => Assert.Equal(["2"], Run("""
        script main
        skater : fly high
        if skater : flies
        say n = 1
        else
        say n = 2
        endif
        endscript
        """));

    /// <summary>The host's lots are the last ones, so the last choice and the highest number come out.</summary>
    [Fact]
    public void AChanceIsDrawnOnceForARun()
    {
        byte[] script =
        [
            .. QbSource.Bytes("script main")[..^1], .. QbSource.Words("say n ="),
            .. QbSource.Random(QbTokenType.KeywordRandom, (1, QbSource.Words("5")), (3, QbSource.Words("6"))),
            .. QbSource.Bytes("\nsay n = RandomRange (1,4)\nendscript")
        ];

        Assert.Equal(["6", "4"], Run(QbSource.Read(script)));
    }

    private static List<string> Run(string text) => Run(QbSource.Read(text));

    private static List<string> Run(Thps3ProQb source)
    {
        var game = new Game(source);
        game.Run();
        return game.Said;
    }

    private sealed class Game : IQbScriptHost
    {
        private static readonly uint Say = QbChecksum.HashLower("say");
        private static readonly uint Stop = QbChecksum.HashLower("stop");
        private readonly Thps3ProQb _source;
        private readonly QbScriptRunner _runner;

        internal Game(Thps3ProQb source)
        {
            _source = source;
            _runner = new QbScriptRunner(this);
        }

        internal List<string> Said { get; } = [];

        internal void Run() => _runner.Run(Function(QbChecksum.HashLower("main"))!);

        public QbScriptBody? Function(uint name) => _source.Lines(name, static choices => choices.Count - 1);

        public Thps3ProQb.Value? Global(uint name) => _source.Global(name);

        public bool Asks(uint name) => false;

        public bool? Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals)
        {
            if (command == Stop)
            {
                _runner.Stop();
                return true;
            }

            if (command != Say)
            {
                return null;
            }

            Said.Add(arguments.Value("n")?.ToString() ?? "nothing");
            return true;
        }

        public float Draw() => 0.999f;
    }
}

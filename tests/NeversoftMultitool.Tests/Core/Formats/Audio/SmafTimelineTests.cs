using NeversoftMultitool.Core.Formats.Audio;
using static NeversoftMultitool.Tests.Core.Formats.Audio.SmafFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafTimelineTests
{
    private static readonly int[] ReplacedSourceOrders = [1];
    private static readonly int[] DirectSourceOrders = [1, 2];

    private static SmafTimeline Timeline(params byte[][] events)
    {
        return SmafTimeline.Create(SmafFile.Parse(Score(Track(1, Sequence(events)))));
    }

    [Fact]
    public void NewNoteReplacesOnlyThePendingStrictlyLaterGateAndPreservesPhase()
    {
        var result = Timeline(Control(0, 0), Note(gate: 10), Note(delta: 1, gate: 2), Nop(9));
        Assert.Equal(["program", "note_on", "note_on", "note_off", "nop"], result.Commands.Select(c => c.Kind));
        Assert.Equal([0, 0, 4, 12, 40], result.Commands.Select(c => c.Milliseconds));
        Assert.Equal([true, false],
            result.Commands.Where(c => c.Kind == "note_on").Select(c => c.Retrigger));
        var replaced = Assert.Single(result.ReplacedGates);
        Assert.Equal(40, replaced.OldOffMilliseconds);
        Assert.Equal(ReplacedSourceOrders, replaced.OldSourceOrders);
        Assert.Equal(2, replaced.ReplacementSourceOrder);
        Assert.Equal(2, result.MaximumNativeNoteCounter);
        Assert.All(result.FinalNativeNoteCounters, n => Assert.Equal(0, n));
    }

    [Fact]
    public void EqualGateTimeOffWinsBeforeNewOnAndIsNotReplaced()
    {
        var result = Timeline(Control(0, 0), Note(gate: 1), Note(delta: 1, gate: 1), Nop());
        Assert.Empty(result.ReplacedGates);
        Assert.Equal(["note_off", "note_on"],
            result.Commands.Where(c => c.Milliseconds == 4).Select(c => c.Kind));
        Assert.All(result.Commands.Where(c => c.Kind == "note_on"), c => Assert.True(c.Retrigger));
    }

    [Fact]
    public void EqualTimeEventsUseStablePreparedQueuesAcrossTracks()
    {
        var sequence = Sequence(Control(0, 0), Control(7, 100), Control(10, 64), Nop());
        var result = SmafTimeline.Create(SmafFile.Parse(Score(Track(2, sequence), Track(1, sequence)), token: TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2, 1, 2, 1, 2, 1, 2], result.Commands.Select(c => c.Track));
        Assert.Equal([0, 4, 0, 4, 0, 4, -1, -1], result.Commands.Select(c => c.Channel));
    }

    [Fact]
    public void ComplementaryRegisterPairCoalescesWithBothOriginalSources()
    {
        var file = SmafFile.Parse(Score(Track(1, Sequence(Control(0, 0), Direct(11, 0x34), Direct(12, 0x21), Nop()))), TestContext.Current.CancellationToken);
        var result = SmafTimeline.Create(file, TestContext.Current.CancellationToken);
        var direct = Assert.Single(result.Commands, c => c.Kind == "direct_on");
        Assert.Equal(0x80000134u, direct.Key);
        Assert.Equal(DirectSourceOrders, direct.SourceOrders);
        Assert.Equal(file.Tracks[0].Events.Skip(1).Take(2).Select(e => e.Offset), direct.SourceOffsets);
        Assert.True(direct.Retrigger);
    }

    [Fact]
    public void ExactlyTenRemainingBytesDoNotTriggerNativePairLookahead()
    {
        var result = Timeline(Control(0, 0), Direct(11, 0x34), Direct(12, 0x21));
        Assert.Equal(["program", "direct_off", "direct_off_queued", "direct_on"],
            result.Commands.Select(c => c.Kind));
        Assert.All(result.Commands, c => Assert.Single(c.SourceOrders));
        Assert.Equal(0x80000034u, result.Commands[1].Key);
        Assert.Equal(0x80000134u, result.Commands[3].Key);
    }

    [Fact]
    public void RegisterLatchesAndNativeByteCounterRetainContinuousUpdatesAndWrap()
    {
        var events = new List<byte[]> { Control(0, 0), Direct(12, 32) };
        for (var i = 0; i < 256; i++)
        {
            events.Add(Direct(11, i, 1));
        }

        events.Add(Nop());
        var notes = Timeline(events.ToArray()).Commands.Where(c => c.Kind == "direct_on").ToArray();
        Assert.Equal(257, notes.Length);
        Assert.True(notes[0].Retrigger);
        Assert.False(notes[255].Retrigger);
        Assert.Equal(0, notes[255].NoteCounter);
        Assert.True(notes[256].Retrigger);
        Assert.Equal(1, notes[256].NoteCounter);
        Assert.Equal(0x800000ffu, notes[256].Key);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 3)]
    [InlineData(11, 3)]
    [InlineData(12, 4)]
    [InlineData(14, 4)]
    public void ShortModulationUsesNativeDepthThresholds(int value, int expected)
    {
        var result = Timeline(Short(2, value), Nop());
        Assert.Equal(expected, result.Commands[0].Value);
        Assert.Equal("modulation", result.Commands[0].Kind);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 31)]
    [InlineData(14, 127)]
    public void ShortExpressionRetainsTheNativeZeroSpecialCase(int value, int expected)
    {
        Assert.Equal(expected, Timeline(Short(0, value), Nop()).Commands[0].Value);
    }

    [Fact]
    public void UnboundVoicesCrossTrackPitchAndPastEndGatesFail()
    {
        Assert.Throws<InvalidDataException>(() => Timeline(Note(), Nop()));
        Assert.Throws<InvalidDataException>(() => Timeline(Control(0, 1), Nop()));
        Assert.Throws<InvalidDataException>(() => Timeline(Control(0, 0), Direct(12, 32, channel: 4), Nop()));
        Assert.Throws<InvalidDataException>(() => Timeline(Control(0, 0), Note(gate: 2), Nop()));
    }
}
// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     The vertical-blank clock against the callback's formulas: <c>Xblanks += 1</c> (C1) and
///     <c>acc += 307; Xblanks = acc &gt;&gt; 8</c> (C2, Spider-Man 2 SLES_036.23), latched as XblanksNow by a render
///     setup every second vertical blank, with each pulse advancing by <c>XblanksNow - XblanksThen</c>, or 1 when the
///     counter went backwards.
/// </summary>
public sealed class PsxVblankClockTests
{
    private const long CounterPeriod = 1L << 32;

    private static readonly PsxVblankClock Ntsc = new(60000.0 / 1001.0, 256, false);
    private static readonly PsxVblankClock PalStepAccumulator = new(60000.0 / 1001.0, 307, true);
    private static readonly PsxVblankClock NtscAccumulator = new(60000.0 / 1001.0, 256, true);

    /// <summary>The render setup runs at every second vertical blank, the first at 0.</summary>
    /// <param name="vblanks">Vertical blanks since the view started.</param>
    /// <param name="setup">The last render setup's vertical blank.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 2)]
    [InlineData(59, 58)]
    [InlineData(60, 60)]
    public void TheRenderSetupLatchesEverySecondVblank(long vblanks, long setup)
    {
        Assert.Equal(setup, PsxVblankClock.RenderSetupAt(vblanks));
        Assert.Throws<ArgumentOutOfRangeException>(() => PsxVblankClock.RenderSetupAt(-1));
    }

    /// <summary>C1 counts one Xblank per vertical blank; the latch and the pulse see every second one.</summary>
    /// <param name="vblanks">Vertical blanks since the view started.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(1000)]
    [InlineData(1001)]
    public void PlainCounterStepsTwoXblanksPerRenderSetup(long vblanks)
    {
        var latched = vblanks - vblanks % 2;

        Assert.Equal((uint)vblanks, Ntsc.XblanksAt(vblanks));
        Assert.Equal((uint)latched, Ntsc.XblanksNowAt(vblanks));
        Assert.Equal(latched, Ntsc.PulseTimeAt(vblanks));
        Assert.Equal((uint)latched, NtscAccumulator.XblanksNowAt(vblanks));
        Assert.Equal(latched, NtscAccumulator.PulseTimeAt(vblanks));
    }

    /// <summary>
    ///     C2 gives floor(307n / 256) Xblanks after n vertical blanks; the render setup latches it at even n, and the
    ///     pulses advance by as many.
    /// </summary>
    /// <param name="vblanks">Vertical blanks since the view started.</param>
    /// <param name="xblanks">floor(307 * vblanks / 256).</param>
    /// <param name="latched">The counter at the last render setup.</param>
    [Theory]
    [InlineData(0, 0u, 0u)]
    [InlineData(1, 1u, 0u)]
    [InlineData(3, 3u, 2u)]
    [InlineData(60, 71u, 71u)]
    [InlineData(1000, 1199u, 1199u)]
    public void AccumulatorStepsThreeHundredSevenTwoHundredFiftySixths(long vblanks, uint xblanks, uint latched)
    {
        Assert.Equal(xblanks, PalStepAccumulator.XblanksAt(vblanks));
        Assert.Equal(latched, PalStepAccumulator.XblanksNowAt(vblanks));
        Assert.Equal(latched, PalStepAccumulator.PulseTimeAt(vblanks));
    }

    /// <summary>
    ///     At the first render setup after the accumulator wraps, the 24-bit counter falls back and the pulse takes one
    ///     Xblank, as the render setup's <c>dt</c> does; on either side each step is the counter's own over two vertical
    ///     blanks.
    /// </summary>
    /// <param name="wrap">Which wrap of the 32-bit accumulator.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void PulseTimeTakesOneXblankWhereTheAccumulatorWraps(int wrap)
    {
        var passed = (long)Math.Ceiling(wrap * 4294967296.0 / 307);
        var setup = PsxVblankClock.RenderSetupAt(passed + 1);
        for (var latched = setup - 8; latched <= setup + 8; latched += 2)
        {
            Assert.Equal(EngineStep(PalStepAccumulator, latched),
                PalStepAccumulator.PulseTimeAt(latched) - PalStepAccumulator.PulseTimeAt(latched - 2));
            Assert.Equal(PalStepAccumulator.PulseTimeAt(latched), PalStepAccumulator.PulseTimeAt(latched + 1));
        }

        Assert.Equal(1L, EngineStep(PalStepAccumulator, setup));
    }

    /// <summary>The plain counter wraps at 2^32 on a render setup, which takes one Xblank there.</summary>
    [Fact]
    public void PulseTimeTakesOneXblankWhereThePlainCounterWraps()
    {
        Assert.Equal(0u, Ntsc.XblanksNowAt(CounterPeriod));
        Assert.Equal(1L, EngineStep(Ntsc, CounterPeriod));
        Assert.Equal(1L, Ntsc.PulseTimeAt(CounterPeriod) - Ntsc.PulseTimeAt(CounterPeriod - 2));
        Assert.Equal(2L, Ntsc.PulseTimeAt(CounterPeriod + 2) - Ntsc.PulseTimeAt(CounterPeriod));
    }

    /// <summary>A second of an NTSC view is 59 whole vertical blanks, of a PAL view 50.</summary>
    [Fact]
    public void VblanksFollowTheDisplayRate()
    {
        var pal = new PsxVblankClock(50.0, 256, false);

        Assert.Equal(59L, Ntsc.VblanksAt(1.0));
        Assert.Equal(119L, Ntsc.VblanksAt(2.0));
        Assert.Equal(50L, pal.VblanksAt(1.0));
        Assert.Equal(0L, pal.VblanksAt(0.0199));
        Assert.Throws<ArgumentOutOfRangeException>(() => Ntsc.VblanksAt(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Ntsc.VblanksAt(double.NaN));
    }

    /// <summary>The render setup's <c>dt</c> at one latch: the latched counter's step since the last, or 1 backwards.</summary>
    private static long EngineStep(PsxVblankClock clock, long latched)
    {
        var now = clock.XblanksAt(latched);
        var then = clock.XblanksAt(latched - 2);
        return now < then ? 1 : now - then;
    }
}

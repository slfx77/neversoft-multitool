// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class J2meRiderClipTimingTests
{
    [Theory]
    [InlineData(0, 0L, 0, false)]
    [InlineData(0, 99L, 64768, false)]
    [InlineData(0, 100L, 0, false)]
    [InlineData(0, 125L, 16384, false)]
    [InlineData(0, long.MaxValue, 4352, false)]
    [InlineData(2, 99L, 64768, false)]
    [InlineData(2, 100L, 65535, true)]
    [InlineData(2, long.MaxValue, 65535, true)]
    public void SamplesTheNativePhaseAndPlaybackBoundary(int mode, long elapsed, int phase, bool complete)
    {
        var timing = J2meRiderClipTiming.FromDurationUnits(2, mode);
        Assert.NotNull(timing);
        Assert.Equal(100, timing.DurationMilliseconds);
        Assert.Equal((phase, complete), timing.Sample(elapsed));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 2)]
    [InlineData(256, 0)]
    [InlineData(2, 1)]
    [InlineData(2, 3)]
    public void AdmitsOnlyPositiveNativeDurationsAndVerifiedModes(int units, int mode) =>
        Assert.Null(J2meRiderClipTiming.FromDurationUnits(units, mode));
}

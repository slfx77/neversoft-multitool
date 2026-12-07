using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public class PsxColourPulseEvaluatorTests
{
    private static PsxColourPulseKey[] RgbCycle(byte interval = 32)
    {
        return
        [
            new PsxColourPulseKey(255, 0, 0, interval),
            new PsxColourPulseKey(0, 255, 0, interval),
            new PsxColourPulseKey(0, 0, 255, interval)
        ];
    }

    [Fact]
    public void Evaluate_AtTheSerializedPlayhead_ReturnsTheFirstKey()
    {
        var colour = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0);

        Assert.Equal(255f, colour.X);
        Assert.Equal(0f, colour.Y);
    }

    /// <summary>
    ///     Half of the 32-frame interval is weight 2048. The GTE floors both
    ///     halves of 127.5: the falling red to 127 (255 - 128) and the rising
    ///     green to 127.
    /// </summary>
    [Fact]
    public void Evaluate_MidInterval_LerpsTowardTheNextKey()
    {
        var colour = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 16);

        Assert.Equal(new Vector3(127, 127, 0), colour);
    }

    /// <summary>
    ///     M3d_PreprocessPulsingColours: weight = (1 &lt;&lt; 12) / 3 = 1365, then
    ///     c0 + floor((c1 - c0) * 1365 / 4096). A falling channel rounds toward
    ///     minus infinity (200 -> 166, not 167), a rising one down (100 -> 133),
    ///     and a one-byte fall happens as soon as the key is left (10 -> 9).
    /// </summary>
    [Fact]
    public void Evaluate_FallingChannel_RoundsTowardMinusInfinity()
    {
        PsxColourPulseKey[] keys = [new(200, 100, 10, 3), new(100, 200, 9, 3)];

        Assert.Equal(new Vector3(200, 100, 10), PsxColourPulseEvaluator.Evaluate(keys, 0, 0));
        Assert.Equal(new Vector3(166, 133, 9), PsxColourPulseEvaluator.Evaluate(keys, 0, 1));
        Assert.Equal(new Vector3(133, 166, 9), PsxColourPulseEvaluator.Evaluate(keys, 0, 2));
        Assert.Equal(new Vector3(100, 200, 9), PsxColourPulseEvaluator.Evaluate(keys, 0, 3));
    }

    /// <summary>A one-byte fall over the longest interval drops at the first tick.</summary>
    [Fact]
    public void Evaluate_OneByteFall_DropsAtTheFirstTick()
    {
        PsxColourPulseKey[] keys = [new(10, 10, 10, 255), new(9, 11, 10, 1)];

        Assert.Equal(new Vector3(9, 10, 10), PsxColourPulseEvaluator.Evaluate(keys, 0, 1));
        Assert.Equal(new Vector3(9, 10, 10), PsxColourPulseEvaluator.Evaluate(keys, 0, 254));
    }

    /// <summary>
    ///     A zero-interval key is passed through in the same tick: it is the
    ///     target of the key before it (red blends toward green) but is never
    ///     the current key, so the walk lands on blue the moment red's interval
    ///     ends. The cycle is 8 frames.
    /// </summary>
    [Theory]
    [InlineData(0, 255, 0, 0)]
    [InlineData(2, 127, 127, 0)]
    [InlineData(4, 0, 0, 255)]
    [InlineData(6, 127, 0, 127)]
    [InlineData(8, 255, 0, 0)]
    public void Evaluate_ZeroIntervalKeyMidPulse_IsOnlyTheTargetOfTheKeyBefore(int frame, int r, int g, int b)
    {
        PsxColourPulseKey[] keys = [new(255, 0, 0, 4), new(0, 255, 0, 0), new(0, 0, 255, 4)];

        Assert.Equal(new Vector3(r, g, b), PsxColourPulseEvaluator.Evaluate(keys, 0, 0, frame));
    }

    /// <summary>A serialized playhead on a zero-interval key moves on before the first draw.</summary>
    [Fact]
    public void Evaluate_SerializedOnAZeroIntervalKey_StartsOnTheNextKey()
    {
        PsxColourPulseKey[] keys = [new(255, 0, 0, 4), new(0, 255, 0, 0), new(0, 0, 255, 4)];

        Assert.Equal(new Vector3(0, 0, 255), PsxColourPulseEvaluator.Evaluate(keys, 1, 0));
    }

    [Fact]
    public void Evaluate_AccumulatorPastSeveralIntervals_WalksToTheRightKey()
    {
        // 64 frames = two whole intervals, landing exactly on the third key.
        var colour = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 64);

        Assert.Equal(0f, colour.X);
        Assert.Equal(0f, colour.Y);
        Assert.Equal(255f, colour.Z);
    }

    [Fact]
    public void Evaluate_WrapsPastTheEndOfTheKeyList()
    {
        // One full cycle (96) returns to the start.
        var start = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0);
        var wrapped = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0, 96);

        Assert.Equal(start, wrapped);
    }

    /// <summary>
    ///     The playhead is periodic in the cycle length, so any frame must agree
    ///     with its wrapped equivalent no matter how far into playback it is.
    ///     Walking one interval per iteration could not reach a far-future frame
    ///     under the evaluator's guard: the walk stopped early with time still
    ///     past the interval, the blend clamped to 1, and the pulse froze on that
    ///     key for the rest of playback. With a 32-frame interval that happened
    ///     about 8,192 frames (~2 minutes at 60 Hz) in.
    /// </summary>
    [Theory]
    [InlineData(8_192)]
    [InlineData(8_208)]
    [InlineData(100_016)]
    [InlineData(1_000_003)]
    public void Evaluate_FarIntoPlayback_AgreesWithTheWrappedFrame(int frameOffset)
    {
        var cycle = PsxColourPulseEvaluator.CycleFrames(RgbCycle());

        var late = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0, frameOffset);
        var wrapped = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0, frameOffset % cycle);

        Assert.Equal(wrapped, late);
    }

    /// <summary>Short intervals reached the old guard sooner — cycle 6, not 96.</summary>
    [Fact]
    public void Evaluate_ShortIntervalsFarIntoPlayback_StillAgreeWithTheWrappedFrame()
    {
        var keys = RgbCycle(2);
        var cycle = PsxColourPulseEvaluator.CycleFrames(keys);

        for (var offset = 10_000; offset < 10_000 + cycle; offset++)
        {
            Assert.Equal(
                PsxColourPulseEvaluator.Evaluate(keys, 0, 0, offset % cycle),
                PsxColourPulseEvaluator.Evaluate(keys, 0, 0, offset));
        }
    }

    /// <summary>
    ///     The freeze presented as "pulses eventually stop", so assert motion
    ///     directly: a run of consecutive late frames must not all be identical.
    /// </summary>
    [Fact]
    public void Evaluate_LateFrames_StillAnimate()
    {
        var first = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0, 500_000);
        var moved = false;
        for (var offset = 500_001; offset < 500_000 + 96; offset++)
        {
            if (PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 0, offset) != first)
            {
                moved = true;
                break;
            }
        }

        Assert.True(moved, "colour pulse stopped animating late in playback");
    }

    /// <summary>A serialized accumulator past one cycle must not shift the phase.</summary>
    [Fact]
    public void Evaluate_AccumulatorPastAWholeCycle_MatchesTheWrappedAccumulator()
    {
        // 200 accumulator frames over a 96-frame cycle wraps to 8.
        var wrapped = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 8);
        var raw = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 0, 200);

        Assert.Equal(wrapped, raw);
    }

    /// <summary>
    ///     Every interval zero would hang the engine's walk; the evaluator holds
    ///     the serialized current key instead, at every frame.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    public void Evaluate_AllZeroIntervals_HoldsTheSerializedKey(int frame)
    {
        PsxColourPulseKey[] keys = [new(10, 20, 30, 0), new(200, 100, 50, 0), new(1, 2, 3, 0)];

        Assert.Equal(new Vector3(200, 100, 50), PsxColourPulseEvaluator.Evaluate(keys, 1, 7, frame));
        Assert.Equal(new Vector3(10, 20, 30), PsxColourPulseEvaluator.Evaluate(keys, 0, 0, frame));
    }

    [Fact]
    public void Locate_AllZeroIntervals_ReportsAHeldKey()
    {
        var playhead = PsxColourPulseEvaluator.Locate(new byte[] { 0, 0, 0 }, 2, 500);

        Assert.Equal(new PsxColourPulsePlayhead(2, 0, 0, 0), playhead);
        Assert.Equal(0, playhead.Weight);
    }

    [Fact]
    public void Locate_SkipsZeroIntervalsAndReportsTheEngineWeight()
    {
        var playhead = PsxColourPulseEvaluator.Locate(new byte[] { 3, 0, 0, 5 }, 0, 4);

        Assert.Equal(new PsxColourPulsePlayhead(3, 0, 1, 5), playhead);
        Assert.Equal((1 << 12) / 5, playhead.Weight);
    }

    /// <summary>
    ///     Packet keys are bytes / 255, so the normalized form must give exactly
    ///     the byte the GTE gives, for every weight, rising and falling.
    /// </summary>
    [Theory]
    [InlineData(200, 100)]
    [InlineData(100, 200)]
    [InlineData(10, 9)]
    [InlineData(0, 255)]
    [InlineData(255, 0)]
    public void InterpolateNormalized_ByteAlignedKeys_MatchTheGteByte(int from, int to)
    {
        for (var weight = 0; weight < PsxColourPulseEvaluator.WeightOne; weight += 7)
        {
            var expected = PsxColourPulseEvaluator.InterpolateChannel(from, to, weight);
            var actual = PsxColourPulseEvaluator.InterpolateNormalized(from / 255f, to / 255f, weight);

            Assert.Equal((float)expected, MathF.Round(actual * 255f));
            Assert.InRange(MathF.Abs(actual - expected / 255f), 0f, 1e-6f);
        }
    }

    /// <summary>
    ///     The exporter's textured packet keys pass through ×255/128 and
    ///     ×128/255; the float noise that leaves must not move a byte step.
    /// </summary>
    [Fact]
    public void InterpolateNormalized_TexturedModulationRoundTrip_StaysByteExact()
    {
        static float Packet(int value) => value / 255f * (255f / 128f) * (128f / 255f);

        for (var from = 0; from <= 255; from += 17)
        {
            for (var to = 0; to <= 255; to += 15)
            {
                for (var weight = 0; weight < PsxColourPulseEvaluator.WeightOne; weight += 251)
                {
                    var expected = PsxColourPulseEvaluator.InterpolateChannel(from, to, weight) / 255f;
                    var actual = PsxColourPulseEvaluator.InterpolateNormalized(Packet(from), Packet(to), weight);

                    Assert.InRange(MathF.Abs(actual - expected), 0f, 1e-5f);
                }
            }
        }
    }

    /// <summary>A key pair that is not whole bytes apart stays within one byte of the continuous blend.</summary>
    [Fact]
    public void InterpolateNormalized_UnalignedKeys_StayWithinOneByte()
    {
        const float from = 0.25f * 37f / 255f;
        const float to = 0.25f * 242f / 255f;
        for (var weight = 0; weight < PsxColourPulseEvaluator.WeightOne; weight += 13)
        {
            var continuous = from + (to - from) * weight / PsxColourPulseEvaluator.WeightOne;
            var actual = PsxColourPulseEvaluator.InterpolateNormalized(from, to, weight);

            Assert.InRange(continuous - actual, -1e-6f, 1f / 255f);
        }
    }

    [Fact]
    public void Evaluate_KeyIndexBeyondTheList_FallsBackToZero()
    {
        var colour = PsxColourPulseEvaluator.Evaluate(RgbCycle(), 99, 0);

        Assert.Equal(255f, colour.X);
    }

    [Fact]
    public void Evaluate_EmptyKeys_ReturnsZero()
    {
        Assert.Equal(Vector3.Zero, PsxColourPulseEvaluator.Evaluate([], 0, 0));
    }

    [Fact]
    public void CycleFrames_SumsEveryInterval()
    {
        Assert.Equal(96, PsxColourPulseEvaluator.CycleFrames(RgbCycle()));
        Assert.Equal(0, PsxColourPulseEvaluator.CycleFrames([new PsxColourPulseKey(1, 2, 3, 0)]));
    }

    /// <summary>
    ///     COLOR_1 alpha is an exact byte code: zero is static and 1..255 are
    ///     1-based channel identifiers.
    /// </summary>
    [Theory]
    [InlineData(1, 1f / 255f, 0)]
    [InlineData(2, 2f / 255f, 1)]
    [InlineData(6, 6f / 255f, 5)]
    public void Lane_RoundTripsAChannel(int oneBasedChannel, float expectedLane, int expectedIndex)
    {
        var lane = PsxColourPulseLane.Encode(oneBasedChannel);

        Assert.Equal(expectedLane, lane);
        Assert.Equal(expectedIndex, PsxColourPulseLane.DecodeIndex(lane));
    }

    [Fact]
    public void Lane_ZeroDecodesToNoChannel()
    {
        Assert.Equal(-1, PsxColourPulseLane.DecodeIndex(0f));
    }

    [Fact]
    public void Lane_RejectsValuesOutsideTheByteCodebook()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PsxColourPulseLane.Encode(256));
    }
}
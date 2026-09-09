using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Audited Zodiac animation state in native update units, with no assumed wall-clock rate.</summary>
public sealed class ZodiacAnimationTimeline
{
    public const string NativeTimingPolicy =
        "Native signed 8.8 cursor per explicit update; source endpoint/reset/reversal rules and signed tick remap; no inferred FPS";

    public const int MaximumUpdate = 65536;
    public const int MaximumSamples = 4096;
    // Native GlobalCounterOffset: ARM-relative 0x18DCB0.
    private readonly GbaThps4RiderModel.ModelInfo _model;

    private ZodiacAnimationTimeline(GbaThps4RiderModel.ModelInfo model, string modelSha256)
    {
        _model = model;
        ModelSha256 = modelSha256;
    }

    public string ModelSha256 { get; }

    /// <summary>Both native consumer and model revision are verified; mutable inputs are snapshotted.</summary>
    public static ZodiacAnimationTimeline Load(byte[] prc, byte[] modelPayload, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prc);
        ArgumentNullException.ThrowIfNull(modelPayload);
        token.ThrowIfCancellationRequested();
        if (prc.Length > 16 * 1024 * 1024 || modelPayload.Length > 2 * 1024 * 1024)
        {
            throw new InvalidDataException("Zodiac animation source exceeds its bounded carrier size");
        }

        _ = ZodiacNativeData.Parse(prc, token);
        var copy = modelPayload.ToArray();
        var pose = ZodiacModelPose.TryCreate(copy, token)
                   ?? throw new NotSupportedException("Unverified Zodiac animation model revision");
        var parsed = GbaThps4RiderModel.TryParsePayload(copy)
                     ?? throw new InvalidDataException("Known Zodiac animation model failed structural validation");
        return new ZodiacAnimationTimeline(parsed, pose.PayloadSha256);
    }

    /// <summary>
    ///     Samples one explicit selection with a fixed per-update step. Counter mode
    ///     additionally requires a literal global-counter value at every sample.
    ///     Out-of-pool native selections are retained as unavailable; image exporters
    ///     must reject the entire requested plan when a physical frame is unavailable.
    /// </summary>
    public Result Evaluate(Selection selection, IReadOnlyList<int> updates,
        IReadOnlyList<int>? globalCounters = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(updates);
        token.ThrowIfCancellationRequested();
        if ((uint)selection.Clip >= _model.ClipCount || selection.Mode > 3 || selection.Step is < 0 or > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "Choose a source clip, mode 0..3 and step 0..65536");
        }

        if (updates.Count is < 1 or > MaximumSamples)
        {
            throw new ArgumentOutOfRangeException(nameof(updates), "Select 1..4096 update samples");
        }

        var requested = updates.ToArray();
        for (var i = 0; i < requested.Length; i++)
        {
            if ((uint)requested[i] > MaximumUpdate || (i > 0 && requested[i] < requested[i - 1]))
            {
                throw new ArgumentException("Updates must be nondecreasing and within 0..65536", nameof(updates));
            }
        }

        var counters = globalCounters?.ToArray();
        if (selection.Counter == null ? counters != null : counters == null || counters.Length != requested.Length)
        {
            throw new ArgumentException(
                "Counter transitions require exactly one explicit counter per update sample; ordinary modes require none");
        }

        var at = _model.ClipTableOffset + selection.Clip * 4;
        var first = I16(_model.Data, at);
        var count = I16(_model.Data, at + 2);
        if (count <= 0 || first < 0)
        {
            throw new InvalidDataException("Clip is empty or exceeds the signed native tick domain");
        }

        var start = selection.StartTick < 0 ? count - 1 : selection.StartTick;
        var end = selection.EndTick < 0 ? count - 1 : selection.EndTick;
        if ((uint)start >= count || (uint)end >= count || selection.TurnTick < -1 || selection.TurnTick >= count)
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "Selected tick endpoints must address this source clip");
        }

        var state = new State(selection.Mode, start << 8, selection.Step, count, start, end,
            selection.TurnTick, Math.Sign(end - start));
        if (selection.Counter is { } transition)
        {
            if ((uint)transition.TargetTick >= count || transition.TargetTick == start ||
                selection.Step is <= 0 or > 256)
            {
                throw new ArgumentOutOfRangeException(nameof(selection),
                    "Counter transition requires distinct clip ticks and step 1..256, yielding a nonzero native divisor");
            }

            state = state with
            {
                Mode = 4,
                CounterStart = start,
                CounterEnd = transition.TargetTick,
                CounterOrigin = transition.Origin,
                CounterDivisor = 256 / selection.Step
            };
        }

        var samples = new Sample[requested.Length];
        var current = 0;
        for (var index = 0; index < samples.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (state.Mode == 4)
            {
                if (index > 0 && requested[index] == requested[index - 1] && counters![index] != counters[index - 1])
                {
                    throw new ArgumentException("Repeated update samples must use the same explicit global counter");
                }

                if (requested[index] > current)
                {
                    state = Advance(state, counters![index]);
                }

                current = requested[index];
            }
            else
            {
                while (current < requested[index])
                {
                    if ((current & 255) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    state = Advance(state);
                    current++;
                }
            }

            var tick = state.Cursor >> 8;
            var absolute = unchecked(first + tick);
            int? physical = (uint)absolute < _model.TickCount ? I16(_model.Data, _model.RemapOffset + absolute * 2) : null;
            if (physical is { } value && (uint)value >= _model.FrameCount)
            {
                physical = null;
            }

            samples[index] = new Sample(requested[index], counters?[index], state, tick, absolute, physical,
                (uint)tick < count, physical == null ? "unavailable-native-frame" : "selected");
        }

        return new Result(ZodiacNativeData.SupportedArmSha256, ModelSha256, NativeTimingPolicy, selection, at,
            _model.Data.AsSpan(at, 4).ToArray(), _model.RemapOffset,
            _model.Data.AsSpan(_model.RemapOffset, _model.TickCount * 2).ToArray(), samples);
    }

    internal static State Advance(State state, int? counter = null)
    {
        var s = state;
        if (s.Mode is 1 or 2 or 3)
        {
            s = s with { Cursor = unchecked(s.Cursor + s.Direction * s.Step) };
        }

        var tick = s.Cursor >> 8;
        if (s.Mode == 1 && unchecked(tick * s.Direction) >= unchecked(s.End * s.Direction))
        {
            s = s.Turn <= 0
                ? s with { Cursor = s.End << 8 }
                : s with { End = s.Turn, Turn = s.End, Direction = -s.Direction };
        }
        else if (s.Mode == 2 && tick >= s.Count)
        {
            s = s with { Cursor = 0 };
        }
        else if (s.Mode == 3 && unchecked(tick * s.Direction) > unchecked(s.End * s.Direction))
        {
            s = s with { Cursor = s.End << 8, Start = s.End, End = s.Start, Direction = -s.Direction };
        }
        else if (s.Mode == 4)
        {
            var span = s.CounterEnd!.Value - s.CounterStart!.Value;
            var length = unchecked(span << 8);
            var phase = unchecked(Divide(unchecked(counter!.Value - s.CounterOrigin!.Value), s.CounterDivisor!.Value) <<
                                  8);
            var period = length > 0 ? unchecked(span << 9) : unchecked(-length << 1);
            phase = Remainder(phase, period);
            if (phase > length)
            {
                phase = unchecked(period - phase);
            }

            var cursor = unchecked((s.CounterStart.Value << 8) + (length > 0 ? phase : -phase));
            if (length > 0 && cursor >> 8 >= s.Count)
            {
                cursor = (s.Count - 1) << 8;
            }
            else if (length <= 0 && cursor < 0)
            {
                cursor = 0;
            }

            s = s with { Cursor = cursor };
        }

        return s;
    }

    // ARM division wraps the INT_MIN / -1 result; C# would throw even in unchecked code.
    private static int Divide(int numerator, int denominator)
    {
        return denominator == -1 && numerator == int.MinValue
            ? int.MinValue
            : numerator / denominator;
    }

    private static int Remainder(int numerator, int denominator)
    {
        return denominator == -1 && numerator == int.MinValue
            ? 0
            : numerator % denominator;
    }

    private static short I16(byte[] bytes, int at)
    {
        return BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at, 2));
    }

    public sealed record Selection(
        int Clip,
        byte Mode = 1,
        int StartTick = 0,
        int EndTick = -1,
        int TurnTick = -1,
        int Step = 128,
        CounterTransition? Counter = null);

    public sealed record CounterTransition(int TargetTick, int Origin);

    public sealed record State(
        byte Mode,
        int Cursor,
        int Step,
        int Count,
        int Start,
        int End,
        int Turn,
        int Direction,
        int? CounterStart = null,
        int? CounterEnd = null,
        int? CounterOrigin = null,
        int? CounterDivisor = null);

    public sealed record Sample(
        int Update,
        int? GlobalCounter,
        State State,
        int Tick,
        int AbsoluteTick,
        int? PhysicalFrame,
        bool WithinSelectedClip,
        string Status);

    public sealed record Result(
        string ArmSha256,
        string ModelSha256,
        string TimingPolicy,
        Selection Selection,
        int ClipOffset,
        byte[] ClipBytes,
        int RemapOffset,
        byte[] RemapBytes,
        Sample[] Samples);
}

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source ct animation state at explicit simulation ticks; ticks are not wall-clock time.</summary>
public sealed class DhjAnimationTimeline
{
    public const int MaximumUpdates = 4096;
    public const long MaximumTick = 1000000;
    public const int FrameDivisor = 32;

    private DhjAnimationTimeline(string caller, int units, int frames, int first, int last, int mode, Update[] updates)
    {
        Caller = caller;
        ClockUnitsPerTick = units;
        SourceFrameCount = frames;
        First = first;
        Last = last;
        Mode = mode;
        Updates = Array.AsReadOnly(updates);
    }

    public string Caller { get; }
    public int ClockUnitsPerTick { get; }
    public int SourceFrameDivisor => FrameDivisor;
    public int SourceFrameCount { get; }
    public int First { get; }
    public int Last { get; }
    public int Mode { get; }
    public IReadOnlyList<Update> Updates { get; }

    public static DhjAnimationTimeline Create(int sourceFrameCount, string caller, IReadOnlyList<long> ticks,
        int first = 0, int? last = null, int mode = 2, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(ticks);
        var end = last ?? sourceFrameCount;
        var units = caller switch
        {
            "prop" => 30,
            "rider" => 80,
            _ => throw Invalid("Select an explicit prop or rider source clock")
        };
        if (sourceFrameCount is < 1 or > 65535 || first < 0 || first > end || end > sourceFrameCount ||
            mode is not (1 or 2))
        {
            throw Invalid("Select an ordered inclusive range inside the action and native mode1 or2");
        }

        if (ticks.Count is < 1 or > MaximumUpdates)
        {
            throw Invalid("Timeline requires 1–4,096 explicit updates");
        }
        // Complete input validation precedes allocating/evaluating the history.
        long previous = -1;
        foreach (var tick in ticks)
        {
            token.ThrowIfCancellationRequested();
            if (tick < previous || tick is < 0 or > MaximumTick)
            {
                throw Invalid("Source ticks must be nondecreasing and within zero to one million");
            }

            previous = tick;
        }

        var states = Trace(sourceFrameCount, ticks.Select(tick => tick * units).ToArray(), first, end, mode, token);
        var output = states.Select((state, i) => new Update(i, ticks[i], state.SourceClock, state.Frame,
            state.ClockOrigin, state.Active, state.LoopReset)).ToArray();
        return new DhjAnimationTimeline(caller, units, sourceFrameCount, first, end, mode, output);
    }

    internal static IReadOnlyList<ClockState> Trace(int sourceFrameCount, IReadOnlyList<long> sourceClocks,
        int first, int end, int mode, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(sourceClocks);
        if (sourceFrameCount is < 1 or > 65535 || first < 0 || first > end || end > sourceFrameCount ||
            mode is not (1 or 2)
            || sourceClocks.Count is < 1 or > MaximumUpdates)
        {
            throw Invalid("Invalid bounded native clock selection");
        }

        long previous = -1;
        foreach (var clock in sourceClocks)
        {
            token.ThrowIfCancellationRequested();
            if (clock < previous || clock is < 0 or > MaximumTick * 80)
            {
                throw Invalid("Source clock history must be bounded and nondecreasing");
            }

            previous = clock;
        }

        var output = new ClockState[sourceClocks.Count];
        long origin = -1;
        var frame = first;
        var active = true;
        for (var i = 0; i < sourceClocks.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var clock = sourceClocks[i];
            var reset = false;
            if (active)
            {
                if (origin == -1)
                {
                    origin = clock;
                }

                frame = first + (int)((clock - origin) / FrameDivisor);
                if (frame > end)
                {
                    if (mode == 2)
                    {
                        frame = first;
                        origin = clock;
                        reset = true;
                    }
                    else
                    {
                        frame = end;
                        active = false;
                        origin = -1;
                    }
                }
            }

            output[i] = new ClockState(clock, frame, origin, active, reset);
        }

        return Array.AsReadOnly(output);
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("DHJ animation: " + message + ".");
    }

    public sealed record Update(
        int Order,
        long Tick,
        long SourceClock,
        int Frame,
        long ClockOrigin,
        bool Active,
        bool LoopReset);

    internal sealed record ClockState(long SourceClock, int Frame, long ClockOrigin, bool Active, bool LoopReset);
}

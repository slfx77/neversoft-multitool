namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed class ThawAnimationTable
{
    private ThawAnimationTable(ThawGraphNodeBinding binding, int tracks, int components, int storage,
        int fraction, int interpolation, int period, IReadOnlyList<int> times,
        IReadOnlyList<ThawAnimationChannel> channels, int? tail)
    {
        Binding = binding;
        TrackCount = tracks;
        Components = components;
        StorageBytes = storage;
        FractionalBits = fraction;
        Interpolation = interpolation;
        PeriodMilliseconds = period;
        KeyMilliseconds = times;
        Channels = channels;
        UnusedPackedTailByte = tail;
    }

    public ThawGraphNodeBinding Binding { get; }
    public int TrackCount { get; }
    public int Components { get; }
    public int StorageBytes { get; }
    public int FractionalBits { get; }
    public int Interpolation { get; }
    public int PeriodMilliseconds { get; }
    public IReadOnlyList<int> KeyMilliseconds { get; }
    public IReadOnlyList<ThawAnimationChannel> Channels { get; }
    public int? UnusedPackedTailByte { get; }

    internal static ThawAnimationTable Parse(ThawGraphNodeBinding binding, IReadOnlyList<int> source,
        int maximumKeys = 40_000, int maximumValues = 100_000, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (maximumKeys is < 0 or > 40_000 || maximumValues is < 0 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumKeys));
        }

        if (source.Count < 7)
        {
            throw Invalid("Truncated key table header");
        }

        var keyCount = source[0];
        var tracks = source[1];
        var components = source[2];
        var storage = source[3];
        var fraction = source[4];
        var interpolation = source[5];
        var period = source[6];
        if (keyCount <= 0 || tracks <= 0 || components is < 1 or > 4 || storage is not (1 or 2) ||
            fraction is < 0 or > 16 || period < 0)
        {
            throw Invalid("Invalid key table dimensions, storage, fixed-point precision or period");
        }

        if (interpolation is not (0 or 1))
        {
            throw new NotSupportedException("THAW animation interpolation selector is not verified.");
        }

        var elements = (long)keyCount * tracks * components;
        var bytes = elements * storage;
        if (keyCount > maximumKeys || elements > maximumValues)
        {
            throw Invalid("Key table exceeds the remaining aggregate key/value budget");
        }

        if (source.Count != 7L + keyCount + (bytes + 1) / 2)
        {
            throw Invalid("Key table does not close at its exact packed boundary");
        }

        if (source.Any(value => value is < short.MinValue or > short.MaxValue))
        {
            throw Invalid("Key table contains a value outside signed-short storage");
        }

        var times = source.Skip(7).Take(keyCount).ToArray();
        if (times[0] < 0 || times.Zip(times.Skip(1), (first, second) => first >= second).Any(value => value) ||
            (period != 0 && period <= times[^1]))
        {
            throw Invalid("Key times are not strictly ordered inside their optional period");
        }

        var channels = new List<ThawAnimationChannel>();
        for (var track = 0; track < tracks; track++)
        {
            var frames = new List<IReadOnlyList<int>>();
            for (var key = 0; key < keyCount; key++)
            {
                token.ThrowIfCancellationRequested();
                var values = new int[components];
                for (var component = 0; component < components; component++)
                {
                    var position = (track * keyCount + key) * components + component;
                    values[component] = storage == 2
                        ? source[7 + keyCount + position]
                        : unchecked((sbyte)(source[7 + keyCount + (position >> 1)] >> ((~position & 1) << 3)));
                }

                frames.Add(values);
            }

            channels.Add(new ThawAnimationChannel(track, frames));
        }

        return new ThawAnimationTable(binding, tracks, components, storage, fraction, interpolation, period, times,
            channels,
            bytes % 2 != 0 ? source[^1] & 255 : null);
    }

    public ThawAnimationSample Sample(int trackIndex, int milliseconds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)trackIndex >= TrackCount)
        {
            throw new ArgumentOutOfRangeException(nameof(trackIndex));
        }

        var time = milliseconds;
        if (PeriodMilliseconds != 0)
        {
            time %= PeriodMilliseconds;
            if (time < 0)
            {
                time += PeriodMilliseconds;
            }
        }

        // Equivalent to the native search for the last key <= time, including
        // its before-first-key sentinel and period-wrap selection.
        var low = 0;
        var high = KeyMilliseconds.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (KeyMilliseconds[middle] <= time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var selected = low - 1;
        if (selected < 0 && PeriodMilliseconds != 0)
        {
            selected = KeyMilliseconds.Count - 1;
        }

        var first = Bound(selected);
        var next = Bound(selected + 1);
        var values = Channels[trackIndex].KeyValues[first].ToArray();
        var effectiveTime = time;
        var firstTime = KeyMilliseconds[first];
        var nextTime = KeyMilliseconds[next];
        if (Interpolation == 1)
        {
            if (first > next)
            {
                if (effectiveTime < nextTime)
                {
                    effectiveTime += PeriodMilliseconds;
                }

                nextTime += PeriodMilliseconds;
            }

            var distance = nextTime - firstTime;
            if (distance != 0)
            {
                var half = Math.Abs(distance >> 1);
                for (var component = 0; component < Components; component++)
                {
                    token.ThrowIfCancellationRequested();
                    var numerator = unchecked((nextTime - effectiveTime) * values[component] +
                                              (effectiveTime - firstTime) *
                                              Channels[trackIndex].KeyValues[next][component]);
                    values[component] = unchecked(numerator + (numerator < 0 ? -half : half)) / distance;
                }
            }
        }

        var fixedValues = values.Select(value => unchecked(value << (16 - FractionalBits))).ToArray();
        return new ThawAnimationSample(milliseconds, time, first, Interpolation == 1 ? next : first, values,
            fixedValues);

        int Bound(int index)
        {
            var loops = PeriodMilliseconds != 0;
            if (index < 0)
            {
                return loops ? KeyMilliseconds.Count - 1 : 0;
            }

            if (index >= KeyMilliseconds.Count)
            {
                return loops ? 0 : KeyMilliseconds.Count - 1;
            }

            return index;
        }
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW key table: " + message + ".");
    }
}

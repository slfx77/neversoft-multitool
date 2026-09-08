namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Authored path-segment timing at explicit native path milliseconds, without gameplay branch selection.</summary>
public sealed record P8AnimationTimeline(
    int Level,
    int Strip,
    int SegmentIndex,
    P8PosePathSegment Segment,
    P8PoseClip Clip,
    IReadOnlyList<P8AnimationSample> Samples)
{
    public const int MaximumSamples = 4096;
    public const int MaximumPathMilliseconds = 4_000_000;
    public const int MaximumDurationMilliseconds = 51_000;

    public static P8AnimationTimeline Create(P8PoseData data, int levelIndex, int stripIndex,
        int segmentIndex, IReadOnlyList<int> elapsedMilliseconds, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(elapsedMilliseconds);
        token.ThrowIfCancellationRequested();
        if (data.Levels.Count is < 1 or > 5 || data.Clips.Count > 253 || data.ClipReferences.Count > 253)
        {
            throw Invalid("Source inventory exceeds the supported profile");
        }

        var levels = data.Levels.Where(level => level.Index == levelIndex).ToArray();
        if (levels.Length != 1 || levels[0].Strips.Count is < 1 or > 32)
        {
            throw Invalid("Selected level is missing or duplicated");
        }

        var strips = levels[0].Strips.Where(strip => strip.Index == stripIndex).ToArray();
        if (strips.Length != 1 || strips[0].Segments.Count > 8192 ||
            (uint)segmentIndex >= strips[0].Segments.Count)
        {
            throw Invalid("Selected path segment is missing or duplicated");
        }

        var segment = strips[0].Segments[segmentIndex];
        if (segment.Kind < 3)
        {
            throw Invalid("Select an authored clip; hidden, time-skip and ragdoll records require runtime state");
        }

        var references = data.ClipReferences.Where(reference => reference.Id == segment.Kind).ToArray();
        if (references.Length != 1 || references[0].ClipOffset != segment.ClipOffset)
        {
            throw Invalid("Selected segment has no exact clip binding");
        }

        var clips = data.Clips.Where(clip => clip.Offset == segment.ClipOffset).ToArray();
        if (clips.Length != 1 || clips[0].Mode is not (0 or 2))
        {
            throw Invalid("Selected clip has an unverified phase mode");
        }

        Validate(segment, clips[0]);
        if (elapsedMilliseconds.Count is < 1 or > MaximumSamples)
        {
            throw Invalid("Select 1–4,096 explicit path times");
        }

        var previous = -1;
        foreach (var elapsed in elapsedMilliseconds)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed < previous || elapsed < 0 || elapsed > segment.DurationMilliseconds)
            {
                throw Invalid("Elapsed path times must be nondecreasing and within the inclusive selected segment");
            }

            previous = elapsed;
        }

        var samples = new P8AnimationSample[elapsedMilliseconds.Count];
        for (var i = 0; i < samples.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            samples[i] = Sample(segment, clips[0].Mode, elapsedMilliseconds[i], i);
        }

        return new P8AnimationTimeline(levelIndex, stripIndex, segmentIndex, segment, clips[0],
            Array.AsReadOnly(samples));
    }

    private static void Validate(P8PosePathSegment segment, P8PoseClip clip)
    {
        if (segment.Repetitions is < 1 or > 4 || segment.Flags is < 0 or > 255 ||
            segment.Repetitions != (segment.Flags >> 6) + 1 || segment.MirrorX != ((segment.Flags & 4) != 0) ||
            segment.DurationMilliseconds is < 1 or > MaximumDurationMilliseconds ||
            segment.StartMilliseconds < 0 || segment.EndMilliseconds > MaximumPathMilliseconds ||
            (long)segment.StartMilliseconds + segment.DurationMilliseconds != segment.EndMilliseconds ||
            new[] { segment.StartX, segment.StartY, segment.EndX, segment.EndY }.Any(v =>
                Math.Abs((long)v) > 1_000_000))
        {
            throw Invalid("Selected source timing, flags or coordinates exceed the supported bounds");
        }

        if (clip.DurationUnits50Ms is < 1 or > 255 || clip.DefaultDurationMilliseconds != clip.DurationUnits50Ms * 50 ||
            (segment.Flags & 32) != 0 != segment.DurationOverrideUnits50Ms.HasValue ||
            segment.DurationOverrideUnits50Ms is < 1 or > 255 ||
            segment.DurationMilliseconds != (segment.DurationOverrideUnits50Ms * 50 ??
                                             clip.DefaultDurationMilliseconds * segment.Repetitions))
        {
            throw Invalid("Selected duration disagrees with its native clip or override");
        }
    }

    private static P8AnimationSample Sample(P8PosePathSegment segment, int mode, int elapsed, int order)
    {
        // Preserve Java int32 overflow and its two separate eight-bit phase shifts.
        // Division has a strictly positive denominator, so C# and Java truncation agree.
        unchecked
        {
            var unwrappedPhase = ((elapsed << 8) * segment.Repetitions / segment.DurationMilliseconds) << 8;
            var requestedPhase = segment.Repetitions == 1 ? unwrappedPhase : unwrappedPhase & 65535;
            var normalizedPhase = mode == 0 ? requestedPhase & 65535 : Math.Clamp(requestedPhase, 0, 65535);
            var x = segment.StartX + (segment.EndX - segment.StartX) * elapsed / segment.DurationMilliseconds;
            var y = segment.StartY + (segment.EndY - segment.StartY) * elapsed / segment.DurationMilliseconds;
            return new P8AnimationSample(order, elapsed, segment.StartMilliseconds + elapsed, unwrappedPhase,
                requestedPhase,
                normalizedPhase, x, y, segment.MirrorX);
        }
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("P8 animation: " + message + ".");
    }
}

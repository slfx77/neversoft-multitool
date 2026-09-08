namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>One explicitly selected PG action, sampled by native graph-update history.</summary>
public sealed record PgAnimationTimeline(
    int Area,
    int NodeIndex,
    int AbsoluteNode,
    int Speed,
    int ActionIndex,
    int ActionDuration,
    int FinalClipEnd,
    IReadOnlyList<PgAnimationClip> Clips,
    IReadOnlyList<PgAnimationSample> Samples)
{
    public const int MaximumSamples = 4096;
    private const int MaximumDuration = 1_000_000;

    public static PgAnimationTimeline Create(PgAnimationGraphData graph, PgBodyData body, int area, int nodeIndex,
        int speed, IReadOnlyList<int> milliseconds, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(milliseconds);
        token.ThrowIfCancellationRequested();
        var sampleCount = milliseconds.Count;
        if (speed is < 1 or > 5 || (uint)area >= (uint)graph.Areas.Count || sampleCount is < 1 or > MaximumSamples)
        {
            throw Invalid("Selected area, speed or history count is outside its bounds.");
        }

        var history = new int[sampleCount];
        for (var i = 0; i < history.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            history[i] = milliseconds[i];
        }

        if (milliseconds.Count != sampleCount)
        {
            throw Invalid("History count changed during the bounded snapshot.");
        }

        if (graph.Areas.Count > 8192 || graph.Nodes.Count > 8192 || graph.Actions.Count > 8192 ||
            graph.MotionKeys.Count > 8192 || body.ClipOffsets.Count > 4096 || body.Clips.Count > 4096)
        {
            throw Invalid("Decoded source tables exceed their count budgets.");
        }

        var selectedArea = graph.Areas[area];
        if ((uint)nodeIndex >= (uint)selectedArea.NodeCount || selectedArea.NodeStart < 0 ||
            selectedArea.NodeStart > graph.Nodes.Count - selectedArea.NodeCount)
        {
            throw Invalid("Selected node is outside the authored area.");
        }

        var absoluteNode = selectedArea.NodeStart + nodeIndex;
        var node = graph.Nodes[absoluteNode];
        if (node.X is < short.MinValue or > short.MaxValue || node.Y is < short.MinValue or > short.MaxValue ||
            node.MirrorCode is < 0 or > 3)
        {
            throw Invalid("Node values have no native short/packed representation.");
        }

        if ((uint)node.Action >= (uint)graph.Actions.Count)
        {
            throw Invalid("Selected action is missing.");
        }

        var action = graph.Actions[node.Action];
        if (action.Kind is not (0 or 1 or 4 or 5 or 6) || action.NativeBytes.Count != 8 ||
            action.NativeShorts.Count != 2)
        {
            throw Invalid("Selected action does not have an ordinary authored clip sequence.");
        }

        if (action.Flags is < 0 or > 240 || (action.Flags & 15) != 0 || action.NativeBytes[0] != action.Kind ||
            action.NativeBytes[1] != unchecked((sbyte)action.Flags) ||
            action.NativeBytes.Any(value => value is < sbyte.MinValue or > sbyte.MaxValue) ||
            action.NativeShorts.Any(value => value is < short.MinValue or > short.MaxValue))
        {
            throw Invalid("Action native fields disagree with their packed record.");
        }

        var clipStartIndex = action.NativeBytes[2];
        var clipCount = action.NativeBytes[3];
        if (clipStartIndex < 0 || clipCount is < 1 or > 127 || clipStartIndex > graph.ClipIds.Count - clipCount)
        {
            throw Invalid("Selected clip-list range is invalid.");
        }

        var clips = new PgAnimationClip[clipCount];
        var actionDuration = 0;
        var finalEnd = 0;
        for (var i = 0; i < clipCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var id = graph.ClipIds[clipStartIndex + i];
            if ((uint)id >= (uint)body.ClipOffsets.Count)
            {
                throw Invalid("Authored clip reference is missing.");
            }

            var offset = body.ClipOffsets[id];
            var matches = body.Clips.Where(c => c.Offset == offset).Take(2).ToArray();
            if (matches.Length != 1)
            {
                throw Invalid("Authored clip offset must bind exactly one decoded record.");
            }

            var clip = matches[0];
            if (clip.DurationUnits50Ms is < -128 or > 127 ||
                clip.SpeedCoefficient is < short.MinValue or > short.MaxValue ||
                clip.Mode is not (0 or 2))
            {
                throw Invalid("Clip timing or mode has no supported native representation.");
            }

            var baseDuration = clip.DurationUnits50Ms * 50;
            var factor = unchecked((clip.SpeedCoefficient * (speed - 1)) << 6) >> 10;
            var duration = unchecked(baseDuration + (unchecked(factor * baseDuration) >> 16));
            actionDuration = unchecked(actionDuration + baseDuration);
            actionDuration = unchecked(actionDuration + (unchecked(factor * actionDuration) >> 16));
            if (duration <= 0 || actionDuration is <= 0 or > MaximumDuration || finalEnd > MaximumDuration - duration)
            {
                throw Invalid("Native action duration is nonpositive or exceeds the timeline budget.");
            }

            finalEnd += duration;
            clips[i] = new PgAnimationClip(id, offset, baseDuration, clip.SpeedCoefficient, factor, duration,
                clip.Mode);
        }

        var previous = -1;
        foreach (var elapsed in history)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed < previous || elapsed < 0 || elapsed > finalEnd)
            {
                throw Invalid("History must be ordered within the selected action's inclusive clip endpoint.");
            }

            previous = elapsed;
        }

        var motionCount = action.NativeBytes[4];
        var motionStart = action.NativeShorts[0];
        if ((action.Flags & 32) != 0)
        {
            if ((motionCount & 1) != 0)
            {
                throw Invalid("Paired motion tracks have an odd key count.");
            }

            motionCount >>= 1;
        }

        var retainedMotionCount = motionCount * ((action.Flags & 32) != 0 ? 2 : 1);
        if (motionCount is < 0 or 1 or > 31 || motionStart < 0 ||
            motionStart > graph.MotionKeys.Count - retainedMotionCount)
        {
            throw Invalid("Motion keys exceed the selected authored track.");
        }

        for (var i = motionStart; i < motionStart + retainedMotionCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var key = graph.MotionKeys[i];
            if (key.Phase is < 0 or > 65535 || key.X is < short.MinValue or > short.MaxValue ||
                key.Y is < short.MinValue or > short.MaxValue)
            {
                throw Invalid("Motion key values have no native representation.");
            }
        }

        var samples = new PgAnimationSample[history.Length];
        var ordinal = 0;
        var start = 0;
        var end = clips[0].Duration;
        for (var i = 0; i < samples.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var elapsed = history[i];
            // Native S/z/d advances only once per call, using a strict end comparison.
            if (elapsed > end)
            {
                if (++ordinal >= clips.Length)
                {
                    throw Invalid("Requested history requires an unselected graph transition.");
                }

                start = end;
                end = checked(end + clips[ordinal].Duration);
            }

            var phase = unchecked(unchecked(elapsed - start) << 8) / (end - start);
            phase = unchecked(phase << 8);
            var normalized = clips[ordinal].Mode == 0 ? phase & 65535 : Math.Clamp(phase, 0, 65535);
            var motionPhase = 0;
            var x = 0;
            var y = 0;
            if (motionCount > 0)
            {
                motionPhase = unchecked(elapsed << 16) / actionDuration;
                (x, y) = Motion(graph.MotionKeys, motionStart, motionCount, motionPhase);
                if (speed > 1 && (action.Flags & 32) != 0)
                {
                    var (fastX, fastY) = Motion(graph.MotionKeys, motionStart + motionCount, motionCount, motionPhase);
                    x = unchecked((5 - speed) * x + (speed - 1) * fastX) >> 2;
                    y = unchecked((5 - speed) * y + (speed - 1) * fastY) >> 2;
                }
            }

            var mirror = node.MirrorCode != 0;
            var playerX = unchecked(node.X * 10 + (mirror ? -x : x));
            var playerY = unchecked(node.Y * 10 + y);
            samples[i] = new PgAnimationSample(i, elapsed, actionDuration, ordinal, clips[ordinal].ClipId, start, end,
                phase, normalized, motionPhase, x, y, playerX, playerY, mirror);
        }

        return new PgAnimationTimeline(area, nodeIndex, absoluteNode, speed, node.Action, actionDuration, finalEnd,
            clips, samples);
    }

    private static (int X, int Y) Motion(IReadOnlyList<PgAnimationMotionKey> keys, int start, int count, int phase)
    {
        var left = start;
        var right = start + 1;
        for (var i = 1; i < count; i++)
        {
            right = start + i;
            if (phase >= keys[left].Phase && phase < keys[right].Phase)
            {
                break;
            }

            left = right;
        }

        var delta = unchecked(phase - keys[left].Phase);
        var distance = keys[right].Phase - keys[left].Phase;
        if (distance <= 0)
        {
            return (unchecked(keys[right].X * 10), unchecked(keys[right].Y * 10));
        }

        var x =
            unchecked(keys[left].X * 10 + unchecked(unchecked(keys[right].X - keys[left].X) * 10 * delta) / distance);
        var y =
            unchecked(keys[left].Y * 10 + unchecked(unchecked(keys[right].Y - keys[left].Y) * 10 * delta) / distance);
        return (x, y);
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG animation: " + message);
    }
}

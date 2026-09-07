namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source integer evaluation of a selected P8 clip phase; no path clock or gameplay simulation.</summary>
public static class P8PoseEvaluator
{
    public static P8EvaluatedPose Evaluate(P8PoseData data, int clipId, int requestedPhase,
        bool mirror = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(data); token.ThrowIfCancellationRequested();
        if (data.JointDefinitions.Count != 25 || data.Poses.Count is < 1 or > 1024 || data.ClipReferences.Count > 253)
            throw Invalid("Pose inventory exceeds the supported profile");
        var references = data.ClipReferences.Where(item => item.Id == clipId).ToArray();
        if (references.Length != 1) throw Invalid("Selected clip reference is missing or duplicated");
        var clips = data.Clips.Where(item => item.Offset == references[0].ClipOffset).ToArray();
        if (clips.Length != 1) throw Invalid("Selected clip record is missing or duplicated");
        var clip = clips[0];
        if (clip.Mode is not (0 or 2)) throw Invalid("Selected native phase mode has not been verified for playback");
        if (clip.Keys.Count is < 1 or > 8192 || clip.Mode == 2 && clip.Keys.Count < 2)
            throw Invalid("Selected clip has no valid key interval");
        var phase = clip.Mode == 0 ? requestedPhase & 65535 : Math.Clamp(requestedPhase, 0, 65535);
        var logicalCount = clip.Keys.Count + (clip.Mode == 0 ? 1 : 0);
        var selected = 0; var search = 1;
        while (search < logicalCount - 1)
        {
            token.ThrowIfCancellationRequested();
            if (phase >= clip.Keys[search].Phase) { selected = search; search++; }
            else { search = logicalCount * 2; break; }
        }
        var wrap = clip.Mode == 0 && search == logicalCount - 1;
        var next = wrap ? 0 : selected + 1;
        var first = clip.Keys[selected]; var second = clip.Keys[next];
        if (first.Phase is < 0 or > 65535 || second.Phase is < 0 or > 65535 ||
            (uint)first.Pose >= data.Poses.Count || (uint)second.Pose >= data.Poses.Count)
            throw Invalid("Selected key fields are invalid");
        var end = wrap ? 65535 : second.Phase;
        if (end == first.Phase) throw Invalid("Selected native interpolation interval has a zero denominator");
        var fraction = P8PoseMath.Divide((phase - first.Phase) << 8, end - first.Phase);
        var source = data.Poses[first.Pose]; var target = data.Poses[second.Pose];
        if (source.Joints.Count != 25 || target.Joints.Count != 25 || first.Selectors.Count != 23)
            throw Invalid("Selected pose or selector inventory is invalid");
        var selectors = new Dictionary<int, P8PoseSelector>();
        foreach (var selector in first.Selectors)
            if (selector.Joint is < 0 or >= 25 || selector.Raw is < 0 or > 15 || !selectors.TryAdd(selector.Joint, selector))
                throw Invalid("Selected interpolation selectors are invalid or duplicated");
        var positions = new List<P8JointPosition>(25);
        for (var index = 0; index < 25; index++)
        {
            token.ThrowIfCancellationRequested();
            var joint = data.JointDefinitions[index];
            if (joint.Index != index || joint.Parent < -1 || joint.Parent >= index || joint.Mirror < -1 || joint.Mirror >= index ||
                joint.MaximumLength is < 1 or > 65535)
                throw Invalid("Joint hierarchy or length is invalid");
            var parent = joint.Parent == -1 ? new P8JointPosition(-1, 0, 0) : positions[joint.Parent];
            int x, y;
            unchecked
            {
                if (joint.Mirror != -1)
                {
                    x = parent.X * 2 - positions[joint.Mirror].X;
                    y = parent.Y * 2 - positions[joint.Mirror].Y;
                }
                else
                {
                    if (!selectors.TryGetValue(index, out var selector)) throw Invalid("Joint selector is missing");
                    var start = source.Joints[index]; var finish = target.Joints[index];
                    if (start.Joint != index || finish.Joint != index ||
                        start.AngleDegrees is not (>= 0 and < 360) || finish.AngleDegrees is not (>= 0 and < 360) ||
                        start.RadialNormalized256 is not (>= 0 and <= 256) || finish.RadialNormalized256 is not (>= 0 and <= 256))
                        throw Invalid("Selected explicit joint codes are invalid");
                    var a = start.AngleDegrees.Value; var b = finish.AngleDegrees.Value;
                    var r = start.RadialNormalized256.Value; var s = finish.RadialNormalized256.Value;
                    var interpolation = selector.Raw & 7; var t = fraction;
                    if (interpolation is 1 or 6) t = t * t >> 8;
                    else if (interpolation is 2 or 7) t = 256 - ((256 - t) * (256 - t) >> 8);
                    else if (interpolation == 3) t = 0;
                    else if (interpolation == 4) t = 256;
                    int dx, dy;
                    if (interpolation <= 4)
                    {
                        var delta = b - a;
                        if ((selector.Raw & 8) != 0)
                        {
                            while (delta is > -180 and < 0 || delta < -360) delta += 360;
                            while (delta is > 0 and < 180 || delta > 360) delta -= 360;
                        }
                        else
                        {
                            while (delta < -180) delta += 360;
                            while (delta > 180) delta -= 360;
                        }
                        var angle = a + (delta * t >> 8);
                        var radius = joint.MaximumLength * (r + ((s - r) * t >> 8)) >> 8;
                        dx = P8PoseMath.Sin(angle) * radius >> 2;
                        dy = P8PoseMath.Cos(angle) * radius >> 2;
                    }
                    else
                    {
                        var x0 = P8PoseMath.Sin(a) * r * joint.MaximumLength >> 10;
                        var y0 = P8PoseMath.Cos(a) * r * joint.MaximumLength >> 10;
                        var x1 = P8PoseMath.Sin(b) * s * joint.MaximumLength >> 10;
                        var y1 = P8PoseMath.Cos(b) * s * joint.MaximumLength >> 10;
                        dx = x0 + ((x1 - x0) >> 8) * t;
                        dy = y0 + ((y1 - y0) >> 8) * t;
                    }
                    x = parent.X + dx; y = parent.Y + dy;
                }
            }
            if (Math.Abs((long)x) > 16_777_216 || Math.Abs((long)y) > 16_777_216)
                throw Invalid("Evaluated joint exceeds the coordinate budget");
            positions.Add(new(index, x, y));
        }
        if (mirror)
            for (var index = 0; index < positions.Count; index++)
                positions[index] = positions[index] with { X = -positions[index].X };
        return new(clipId, clip.Offset, requestedPhase, phase, selected, next, fraction, mirror, positions);
    }

    private static InvalidDataException Invalid(string message) => new("P8 pose evaluation: " + message + ".");
}

public sealed record P8JointPosition(int Joint, int X, int Y);
public sealed record P8EvaluatedPose(int ClipId, int ClipOffset, int RequestedPhase, int Phase, int FirstKeyIndex,
    int NextKeyIndex, int Fraction256, bool Mirror, IReadOnlyList<P8JointPosition> PositionsQ8);

internal static class P8PoseMath
{
    internal static int Divide(int first, int second)
    {
        if (second == 0) throw new InvalidDataException("Undefined native integer division.");
        return first == int.MinValue && second == -1 ? int.MinValue : first / second;
    }
    private static int Normalize(int angle)
    {
        angle %= 360;
        if (angle > 180) angle -= 360;
        if (angle < -180) angle += 360;
        return angle;
    }
    internal static int Sin(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135) return Sin(180 - angle);
        if (angle > 45) return Cos(angle - 90);
        if (angle < -135) return -Sin(angle + 180);
        if (angle < -45) return -Cos(angle + 90);
        unchecked
        {
            var x = angle * 143 >> 3;
            var t = Divide((x * x >> 11) * x, 3) >> 10;
            return x - t + (Divide((t * x >> 12) * x, 5) >> 10);
        }
    }
    internal static int Cos(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135) return -Cos(180 - angle);
        if (angle > 45) return Sin(90 - angle);
        if (angle < -135) return -Cos(angle + 180);
        if (angle < -45) return Sin(90 + angle);
        unchecked
        {
            var x = angle * 143 >> 3; var t = x * x >> 11;
            return 1024 - t + ((Divide(t * x, 3) >> 10) * x >> 12);
        }
    }
    internal static int Root(int value)
    {
        var result = value;
        if (value > 0)
            while (true)
            {
                var prior = result;
                result = unchecked(prior + Divide(value, prior)) >> 1;
                if (result >= prior || result <= 0) break;
            }
        return result;
    }
    internal static int Angle16(int dx, int dy)
    {
        if (Math.Abs((long)dx) > 4096 || Math.Abs((long)dy) > 4096)
            throw new InvalidDataException("P8 body direction exceeds its native arithmetic budget.");
        if (dx == 0 && dy == 0) return 0;
        unchecked
        {
            var x = dx; var y = -dy;
            while (x is > -2048 and < 2048 && y is > -2048 and < 2048) { x <<= 1; y <<= 1; }
            while (x > 4096 || y > 4096 || x < -4096 || y < -4096) { x >>= 1; y >>= 1; }
            var vertical = Math.Abs(y) > Math.Abs(x);
            var result = vertical ? 0 : -1440;
            var t = Divide((vertical ? x : y) << 10, Root(x * x + y * y));
            if ((vertical ? y : x) > 0) result += 2880;
            else t = -t;
            var squared = t * t;
            var polynomial = 77 + (squared * 46 >> 20);
            polynomial = 171 + (squared * polynomial >> 20);
            polynomial = 1024 + (squared * polynomial >> 20);
            polynomial = ((t * polynomial >> 4) * 3667 + 131072) >> 18;
            result += (vertical ? -1 : 1) * polynomial;
            return result < 0 ? result + 5760 : result;
        }
    }
}

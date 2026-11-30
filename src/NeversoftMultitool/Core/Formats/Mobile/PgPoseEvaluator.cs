namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>PG's selected clip phase, component order and rounded integer joint evaluation.</summary>
public static class PgPoseEvaluator
{
    public static PgEvaluatedPose Sample(PgBodyData data, int clipId, int requestedPhase,
        bool mirror = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        token.ThrowIfCancellationRequested();
        if (data.Joints.Count != 25 || data.Poses.Count is < 1 or > 1024 ||
            data.ClipOffsets.Count is < 1 or > 256 || data.Clips.Count > 256 ||
            data.OrderTransitions.Count > 256 || data.Orders.Count is < 1 or > 64 ||
            data.AngleBits is not (5 or 6 or 8))
        {
            throw Invalid("Unsupported pose inventory");
        }

        if ((uint)clipId >= data.ClipOffsets.Count)
        {
            throw Invalid("Selected clip reference is missing");
        }

        var clips = data.Clips.Where(item => item.Offset == data.ClipOffsets[clipId]).ToArray();
        if (clips.Length != 1)
        {
            throw Invalid("Selected clip record is missing or duplicated");
        }

        var clip = clips[0];
        if (clip.Mode is not (0 or 2))
        {
            throw Invalid("Selected native phase mode has not been verified");
        }

        if (clip.Keys.Count is < 1 or > 8192 || clip is { Mode: 2, Keys.Count: < 2 })
        {
            throw Invalid("Selected clip has no valid interval");
        }

        foreach (var key in clip.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (key.Phase is < 0 or > 65535 || (uint)key.Pose >= data.Poses.Count)
            {
                throw Invalid("Selected clip key fields are invalid");
            }
        }

        var (phase, selected, next, wrap, end) = FindInterval(clip, requestedPhase, token);
        var first = clip.Keys[selected];
        var second = clip.Keys[next];
        if (end == first.Phase)
        {
            throw Invalid("Selected native interpolation interval has a zero denominator");
        }

        var fraction = PgPoseMath.Divide((phase - first.Phase) << 8, end - first.Phase);
        var orderKey = selected;
        if ((fraction & 128) != 0)
        {
            orderKey = wrap ? 0 : selected + 1;
        }

        var transitions = data.OrderTransitions.Where(item => item.Clip == clipId).ToArray();
        if (transitions.Length != 1 || transitions[0].Records.Count > 255)
        {
            throw Invalid("Selected component-order transitions are missing or invalid");
        }

        var orderIndex = 0;
        foreach (var transition in transitions[0].Records)
        {
            if (transition.Length != 2 || transition[0] is < 0 or > 255 || transition[1] is < 0 or > 63)
            {
                throw Invalid("Component-order transition fields are invalid");
            }

            if (transition[0] << 16 <= orderKey << 16)
            {
                orderIndex = transition[1];
            }
        }

        var orders = data.Orders.Where(item => item.Index == orderIndex).ToArray();
        if (orders.Length != 1 || orders[0].Components.Count != 18 ||
            orders[0].Components.Any(value => value is < 0 or >= 18) || orders[0].Components.Distinct().Count() != 18)
        {
            throw Invalid("Selected component order is missing or invalid");
        }

        var source = Codes(data.Poses[first.Pose]);
        var target = Codes(data.Poses[second.Pose]);
        if (first.Selectors.Length != 24 || first.Selectors.Any(value => !Uri.IsHexDigit(value)))
        {
            throw Invalid("Selected interpolation selectors are invalid");
        }

        var positions = new List<PgJointPosition>(25);
        var decisions = new List<PgJointDecision>(23);
        var explicitIndex = 0;
        var roots = 0;
        for (var index = 0; index < 25; index++)
        {
            token.ThrowIfCancellationRequested();
            var joint = data.Joints[index];
            if (joint.Index != index || joint.Parent < -1 || joint.Parent >= index ||
                joint.Mirror < -1 || joint.Mirror >= index || joint.Maximum is < 1 or > 65535 ||
                (joint.Parent == -1 && joint.Mirror != -1))
            {
                throw Invalid("Joint hierarchy or length is invalid");
            }

            if (joint.Parent == -1)
            {
                roots++;
            }

            var parent = joint.Parent == -1 ? new PgJointPosition(-1, 0, 0) : positions[joint.Parent];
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
                    if (explicitIndex >= 23 || joint.ExplicitIndex != explicitIndex ||
                        joint.RadialBits is < 1 or > 15 ||
                        !source.TryGetValue(index, out var start) || !target.TryGetValue(index, out var finish) ||
                        start.Angle < 0 || start.Angle >= 1 << data.AngleBits ||
                        finish.Angle < 0 || finish.Angle >= 1 << data.AngleBits ||
                        start.Radial < 0 || start.Radial >= 1 << joint.RadialBits ||
                        finish.Radial < 0 || finish.Radial >= 1 << joint.RadialBits)
                    {
                        throw Invalid("Selected explicit joint codes are invalid");
                    }

                    var selector = Convert.ToInt32(first.Selectors[explicitIndex++].ToString(), 16);
                    var a = ((start.Angle << (8 - data.AngleBits)) * 360) >> 8;
                    var b = ((finish.Angle << (8 - data.AngleBits)) * 360) >> 8;
                    var r = PgPoseMath.Divide(start.Radial << 8, (1 << joint.RadialBits) - 1);
                    var s = PgPoseMath.Divide(finish.Radial << 8, (1 << joint.RadialBits) - 1);
                    var interpolation = selector & 7;
                    var t = fraction;
                    if (interpolation is 1 or 6)
                    {
                        t = (t * t) >> 8;
                    }
                    else if (interpolation is 2 or 7)
                    {
                        t = 256 - (((256 - t) * (256 - t)) >> 8);
                    }
                    else if (interpolation == 3)
                    {
                        t = 0;
                    }
                    else if (interpolation == 4)
                    {
                        t = 256;
                    }

                    int dx, dy;
                    if (interpolation <= 4)
                    {
                        var delta = b - a;
                        if ((selector & 8) != 0)
                        {
                            while (delta is > -180 and < 0 || delta < -360)
                            {
                                delta += 360;
                            }

                            while (delta is > 0 and < 180 || delta > 360)
                            {
                                delta -= 360;
                            }
                        }
                        else
                        {
                            while (delta < -180)
                            {
                                delta += 360;
                            }

                            while (delta > 180)
                            {
                                delta -= 360;
                            }
                        }

                        var angle = a + PgPoseMath.Truncate8(delta * t);
                        var radius = PgPoseMath.Truncate8(joint.Maximum * (r + PgPoseMath.Truncate8((s - r) * t)));
                        dx = PgPoseMath.Round(PgPoseMath.Sin(angle) * radius, 2);
                        dy = PgPoseMath.Round(PgPoseMath.Cos(angle) * radius, 2);
                    }
                    else
                    {
                        var x0 = PgPoseMath.Round(PgPoseMath.Sin(a) * r * joint.Maximum, 10);
                        var y0 = PgPoseMath.Round(PgPoseMath.Cos(a) * r * joint.Maximum, 10);
                        var x1 = PgPoseMath.Round(PgPoseMath.Sin(b) * s * joint.Maximum, 10);
                        var y1 = PgPoseMath.Round(PgPoseMath.Cos(b) * s * joint.Maximum, 10);
                        dx = x0 + PgPoseMath.Round(x1 - x0, 8) * t;
                        dy = y0 + PgPoseMath.Round(y1 - y0, 8) * t;
                    }

                    x = parent.X + dx;
                    y = parent.Y + dy;
                    decisions.Add(new PgJointDecision(index, selector, a, b, r, s, t, dx, dy));
                }
            }

            if (Math.Abs((long)x) > 16_777_216 || Math.Abs((long)y) > 16_777_216)
            {
                throw Invalid("Evaluated joint exceeds the coordinate budget");
            }

            positions.Add(new PgJointPosition(index, x, y));
        }

        if (explicitIndex != 23 || roots != 2)
        {
            throw Invalid("Joint inventory differs from the source profile");
        }

        if (mirror)
        {
            for (var index = 0; index < positions.Count; index++)
            {
                positions[index] = positions[index] with { X = -positions[index].X };
            }
        }

        return new PgEvaluatedPose(clipId, clip.Offset, requestedPhase, phase, selected, next, wrap, fraction, orderKey,
            orderIndex,
            mirror, orders[0].Components.ToArray(), positions, decisions);
    }

    internal static bool SupportsPhase(PgBodyClip clip, int phase, CancellationToken token = default)
    {
        if (clip.Mode is not (0 or 2) || clip.Keys.Count == 0 || clip is { Mode: 2, Keys.Count: < 2 })
        {
            return false;
        }

        var interval = FindInterval(clip, phase, token);
        return clip.Keys[interval.Selected].Phase != interval.End;
    }

    private static (int Phase, int Selected, int Next, bool Wrap, int End) FindInterval(
        PgBodyClip clip, int requestedPhase, CancellationToken token)
    {
        var phase = clip.Mode == 0 ? requestedPhase & 65535 : Math.Clamp(requestedPhase, 0, 65535);
        var lastStart = clip.Keys.Count - (clip.Mode == 0 ? 1 : 2);
        var selected = 0;
        // Authored phase lists can run backwards. The handset stops at the first higher key.
        while (selected < lastStart && phase >= clip.Keys[selected + 1].Phase)
        {
            token.ThrowIfCancellationRequested();
            selected++;
        }

        var wrap = clip.Mode == 0 && selected == lastStart;
        var next = wrap ? 0 : selected + 1;
        return (phase, selected, next, wrap, wrap ? 65535 : clip.Keys[next].Phase);
    }

    private static Dictionary<int, PgBodyJointCode> Codes(PgBodyPose pose)
    {
        if (pose.Codes.Count != 23)
        {
            throw Invalid("Selected pose code inventory is invalid");
        }

        var result = new Dictionary<int, PgBodyJointCode>();
        if (pose.Codes.Any(code => code.Joint is < 0 or >= 25 || !result.TryAdd(code.Joint, code)))
        {
            throw Invalid("Selected pose joint codes are invalid or duplicated");
        }

        return result;
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG pose evaluation: " + message + ".");
    }
}

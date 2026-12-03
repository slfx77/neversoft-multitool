// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Samples the Wii ghost and advances its animation tree in original component order.</summary>
internal sealed class DhjWiiGhostFramePlayback(DhjWiiGhostReplay replay,
    IReadOnlyList<DhjWiiGhostClip> clips, DhjWiiGhostClip? defaultFallback)
{
    private readonly DhjWiiGhostPlayback _ghost = new(replay);
    private readonly Dictionary<uint, DhjWiiGhostClip> _clips = clips.ToDictionary(static clip => clip.Cue);
    private readonly List<DhjWiiGhostBranch> _branches = [];
    private IReadOnlyList<DhjWiiGhostBranch> _visible = [];
    private float _elapsed;

    internal bool TryAdvance(float deltaSeconds, out DhjWiiGhostFrameSample frame)
    {
        frame = default;
        var nextElapsed = _elapsed + deltaSeconds;
        if (!float.IsFinite(nextElapsed) || deltaSeconds < 0)
        {
            throw new ArgumentException("Ghost frame intervals must be finite, nonnegative seconds.", nameof(deltaSeconds));
        }
        if (!_ghost.TryAdvance(_elapsed, out var pose))
        {
            return false;
        }

        if (pose.AnimationChecksum != 0)
        {
            var command = _clips[pose.AnimationChecksum];
            var animation = command.Animation is not null ? command : command.Ambiguous ? null : defaultFallback;
            // Every dispatched cue appends a fresh Play node, including repetitions of the same cue.
            _branches.Add(new(pose.AnimationChecksum, pose.Tick, animation, 0, 1));
        }

        _elapsed = nextElapsed;
        var suspended = pose.Tick + 1 == replay.EndTick;
        if (!suspended)
        {
            AdvanceTree(deltaSeconds);
            _visible = _branches.ToArray();
        }
        // The ghost suspends AnimTree on its last update, leaving the preceding evaluated pose visible.
        frame = new(pose, deltaSeconds, suspended, _visible);
        return true;
    }

    private void AdvanceTree(float delta)
    {
        var loss = delta / DhjWiiGhostPlayback.AnimationBlendSeconds;
        // Decay each older branch before advancing any surviving timer. The newest stays at full retention.
        for (var index = _branches.Count - 2; index >= 0; index--)
        {
            var branch = _branches[index];
            var retention = branch.Retention - loss;
            if (retention <= 0)
            {
                _branches.RemoveAt(index);
                continue;
            }
            _branches[index] = branch with { Retention = retention };
        }
        for (var index = 0; index < _branches.Count; index++)
        {
            var branch = _branches[index];
            var progress = MathF.Min(branch.Progress + delta, DhjWiiGhostPlayback.AnimationTimerSeconds);
            _branches[index] = branch with { Progress = progress };
        }
    }
}

internal readonly record struct DhjWiiGhostFrameSample(DhjWiiGhostPoseSample Pose, float DeltaSeconds,
    bool TreeSuspended, IReadOnlyList<DhjWiiGhostBranch> AnimationBranches);

internal readonly record struct DhjWiiGhostBranch(uint Cue, uint StartTick, DhjWiiGhostClip? Source,
    float Progress, float Retention)
{
    internal float? ClipSeconds => Source?.Animation is { } animation
        ? (Progress / DhjWiiGhostPlayback.AnimationTimerSeconds) * animation.Duration
        : null;
}

// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Advances one original simulation update at a time through a saved Wii ghost.</summary>
internal sealed class DhjWiiGhostPlayback(DhjWiiGhostReplay replay)
{
    // The retail playGhost sender passes this float to DegenerateBlend_AddBranch.
    internal const float AnimationBlendSeconds = 0.1f;
    // The sender leaves the timer's duration asset unspecified. Play uses the nominal second.
    internal const float AnimationTimerSeconds = 1f;

    private uint _tick;
    private float _timeSeconds;
    private int _next;
    private DhjWiiGhostKey _previous;
    private Matrix4x4 _previousRotation;
    private Matrix4x4 _nextRotation;

    internal bool TryAdvance(float elapsedSeconds, out DhjWiiGhostPoseSample sample)
    {
        sample = default;
        if (!float.IsFinite(elapsedSeconds) || elapsedSeconds < _timeSeconds || (_tick == 0 && elapsedSeconds != 0))
        {
            throw new ArgumentException("Ghost playback times must start at zero and advance without going backward.",
                nameof(elapsedSeconds));
        }
        if (_tick >= replay.EndTick)
        {
            return false;
        }

        var tick = _tick++;
        _timeSeconds = elapsedSeconds;
        var keys = replay.Keys;
        if (tick == 0)
        {
            _previous = keys[0];
            _previousRotation = _nextRotation = DhjWiiGhostOrientation.AtKey(_previous.AnglesRadians);
            sample = AtKey(tick, elapsedSeconds, _previous, _previousRotation, _previous.AnimationChecksum);
            return true;
        }
        if (keys.Count == 1)
        {
            sample = AtKey(tick, elapsedSeconds, _previous, _previousRotation, 0);
            return true;
        }

        var animation = 0u;
        var last = keys.Count - 1;
        if (elapsedSeconds >= keys[last].TimeSeconds)
        {
            // The original emits the final cue only if the cached next row has not reached it.
            if (_next != last)
            {
                _next = last;
                _nextRotation = DhjWiiGhostOrientation.AtKey(keys[last].AnglesRadians);
                animation = keys[last].AnimationChecksum;
            }
            sample = AtKey(tick, elapsedSeconds, keys[last], _nextRotation, animation);
            return true;
        }

        if (elapsedSeconds >= keys[_next].TimeSeconds)
        {
            // The original advances the cached bracket by one key on an ordinary update.
            _previous = keys[_next++];
            _previousRotation = _nextRotation;
            animation = _previous.AnimationChecksum;
            _nextRotation = DhjWiiGhostOrientation.AtKey(keys[_next].AnglesRadians);
        }
        var next = keys[_next];
        var duration = next.TimeSeconds - _previous.TimeSeconds;
        var fraction = duration == 0 ? 0 : (elapsedSeconds - _previous.TimeSeconds) / duration;
        var transform = DhjWiiGhostOrientation.Interpolate(_previousRotation, _nextRotation, fraction);
        transform.Translation = fraction switch
        {
            <= 0 => _previous.Position,
            >= 1 => next.Position,
            _ => _previous.Position + (next.Position - _previous.Position) * fraction
        };
        var distance = _previous.GhostDistance + (next.GhostDistance - _previous.GhostDistance) * fraction;
        sample = new(tick, elapsedSeconds, distance, animation, transform);
        return true;
    }

    private static DhjWiiGhostPoseSample AtKey(uint tick, float elapsedSeconds, DhjWiiGhostKey key,
        Matrix4x4 rotation, uint animation)
    {
        rotation.Translation = key.Position;
        return new(tick, elapsedSeconds, key.GhostDistance, animation, rotation);
    }
}

internal readonly record struct DhjWiiGhostPoseSample(uint Tick, float TimeSeconds, float GhostDistance,
    uint AnimationChecksum, Matrix4x4 Transform);

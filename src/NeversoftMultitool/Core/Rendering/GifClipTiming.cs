// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Samples one complete source clip and rounds its cumulative frame boundaries to GIF centiseconds.</summary>
internal sealed class GifClipTiming
{
    private readonly long _centiseconds;

    internal GifClipTiming(double duration, int framesPerSecond)
    {
        if (!double.IsFinite(duration) || duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        if (framesPerSecond is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        Duration = duration;
        _centiseconds = Math.Max(1L, checked((long)Math.Round(duration * 100, MidpointRounding.AwayFromZero)));
        // Sample a complete loop without duplicating its terminal pose.
        FrameCount = Math.Max(1, checked((int)Math.Min(_centiseconds,
            Math.Round(duration * framesPerSecond, MidpointRounding.AwayFromZero))));
    }

    internal int FrameCount { get; }
    internal double Duration { get; }
    internal float SampleTime(int index) => (float)(Duration * index / FrameCount);
    internal int Delay(int index) => checked((int)(Boundary(index + 1) - Boundary(index)));

    private long Boundary(int frame) => (long)Math.Round((double)frame * _centiseconds / FrameCount,
        MidpointRounding.AwayFromZero);
}

// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A clip the game plays as whole frames. Frame k is shown from <c>k / FramesPerSecond</c> until frame k + 1
///     replaces it, and the last frame is held for one tick like every other, so the clip lasts
///     <c>FrameCount / FramesPerSecond</c>: one tick past its last key. The clip's channels hold
///     <see cref="ModelAnimationInterpolation.Step" /> keys at those whole-frame times, and each export writer states
///     the length in its own format.
/// </summary>
public sealed class ModelAnimationWholeFrames
{
    /// <summary>Records a clip of <paramref name="frameCount" /> frames, each held for one tick.</summary>
    /// <param name="frameCount">Stored frames, at least one.</param>
    /// <param name="framesPerSecond">The engine's tick rate, positive and finite.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     The count or the rate is not positive, or the rate is not finite.
    /// </exception>
    public ModelAnimationWholeFrames(int frameCount, float framesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        if (!float.IsFinite(framesPerSecond) || framesPerSecond <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        }

        FrameCount = frameCount;
        FramesPerSecond = framesPerSecond;
    }

    /// <summary>Stored frames, each held for one tick.</summary>
    public int FrameCount { get; }

    /// <summary>The tick rate the frames are held at.</summary>
    public float FramesPerSecond { get; }

    /// <summary>The clip length, with every frame, the last included, held for one tick.</summary>
    public float DurationSeconds => FrameCount / FramesPerSecond;
}

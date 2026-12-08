// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Writes a whole-frame clip's length into glTF. glTF has no clip length of its own: a player ends the clip on
///     its latest key time, so a looping player would show the last whole frame for no time at all. A Step channel of
///     a <see cref="ModelAnimationWholeFrames" /> clip is therefore written with one more key at the clip's length,
///     repeating the last frame, so the last frame is held for one tick and the clip lasts
///     <c>FrameCount / FramesPerSecond</c>. The model document is not changed.
/// </summary>
internal static class GltfWholeFrameHold
{
    /// <summary>Returns the keys to write for one channel of the clip.</summary>
    /// <param name="channel">The document's channel, which is never modified.</param>
    /// <param name="wholeFrames">The clip's whole-frame length, or null for a clip that ends on its last key.</param>
    /// <returns>The channel itself, or a written copy ending in the held last frame.</returns>
    internal static ModelAnimationChannel Close(ModelAnimationChannel channel, ModelAnimationWholeFrames? wholeFrames)
    {
        if (wholeFrames is null || channel.Interpolation != ModelAnimationInterpolation.Step || channel.KeyCount == 0)
        {
            return channel;
        }

        var end = wholeFrames.DurationSeconds;
        if (end <= channel.Times[^1])
        {
            return channel;
        }

        var stride = channel.ValueStride;
        var times = new float[channel.KeyCount + 1];
        Array.Copy(channel.Times, times, channel.KeyCount);
        times[^1] = end;
        var values = new float[channel.Values.Length + stride];
        Array.Copy(channel.Values, values, channel.Values.Length);
        Array.Copy(channel.Values, channel.Values.Length - stride, values, channel.Values.Length, stride);
        return new ModelAnimationChannel
        {
            SkeletonIndex = channel.SkeletonIndex,
            BoneIndex = channel.BoneIndex,
            Property = channel.Property,
            Times = times,
            Values = values,
            Interpolation = channel.Interpolation
        };
    }
}

using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class ModelAnimation
{
    public required string Name { get; init; }

    internal PspNativePoseAnimation? NativePspPose { get; init; }
    internal int NativePspSkeletonIndex { get; init; }

    /// <summary>
    ///     Set when the game plays this clip as whole frames: its channels hold Step keys at whole-frame times, and
    ///     the clip lasts one tick past its last key. Null when the last key ends the clip.
    /// </summary>
    public ModelAnimationWholeFrames? WholeFrames { get; init; }

    /// <summary>The clip length when it is longer than the last key time; null when the last key ends the clip.</summary>
    public float? DurationSeconds => WholeFrames?.DurationSeconds;

    /// <summary>Bone TRS tracks. Empty for a clip that animates only by morphing.</summary>
    public List<ModelAnimationChannel> Channels { get; } = [];

    /// <summary>Original discrete GX selection poses for both independently transformed player components.</summary>
    internal List<ModelJointMatrixSamples> NdsSelectionSamples { get; } = [];

    /// <summary>
    ///     Optional morph-weight track, for formats that animate by blending
    ///     complete posed vertex sets rather than by transforming a skeleton.
    /// </summary>
    public ModelMorphChannel? MorphChannel { get; init; }
}

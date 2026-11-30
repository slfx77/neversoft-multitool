using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class ModelAnimation
{
    public required string Name { get; init; }

    internal PspNativePoseAnimation? NativePspPose { get; init; }
    internal int NativePspSkeletonIndex { get; init; }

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

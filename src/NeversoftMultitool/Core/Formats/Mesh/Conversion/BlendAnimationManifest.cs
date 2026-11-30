using System.Text.Json.Nodes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendAnimationManifest
{
    public required string Name { get; init; }
    public required List<BlendAnimationChannelManifest> Channels { get; init; }

    // Here nodes are source bone slots, scoped by NativePspSkeletonIndex;
    // GLB export independently remaps them to emitted logical node indices.
    public JsonObject? NativePspPose { get; init; }
    public int? NativePspSkeletonIndex { get; init; }

    public IReadOnlyList<BlendJointMatrixSamples>? NdsSelectionSamples { get; init; }

    /// <summary>
    ///     Null unless the animation drives morph weights; an animation may
    ///     carry only this and no bone channels (the GBA skater has no skeleton).
    /// </summary>
    public BlendMorphChannelManifest? MorphChannel { get; init; }
}

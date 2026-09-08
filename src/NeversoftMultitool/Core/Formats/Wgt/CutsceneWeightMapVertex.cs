namespace NeversoftMultitool.Core.Formats.Wgt;

/// <summary>One raw three-weight/three-index tuple from the compiled WGT arrays.</summary>
public sealed record CutsceneWeightMapVertex(
    float Weight0,
    float Weight1,
    float Weight2,
    sbyte BoneIndex0,
    sbyte BoneIndex1,
    sbyte BoneIndex2)
{
    /// <summary>
    ///     The opaque 32-bit lane that precedes the weight and bone-index lanes in version 2.
    ///     It is preserved losslessly for inspection, but its runtime meaning is not inferred.
    /// </summary>
    public uint? Version2UnknownLeadingRawWord { get; init; }

    public float[] Weights => [Weight0, Weight1, Weight2];

    public sbyte[] BoneIndices => [BoneIndex0, BoneIndex1, BoneIndex2];
}

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendBoneManifest
{
    public required string Name { get; init; }
    public int ParentIndex { get; init; } = -1;
    public required float[] LocalTransform { get; init; }
    public required float[] InverseBindMatrix { get; init; }
    public uint NativeChecksum { get; init; }
    public float[]? BindTranslation { get; init; }
    public float[]? BindRotation { get; init; }
    public float[]? BindScale { get; init; }

    /// <summary>Set on a bone that turns about one of its own axes toward the camera (<see cref="BlendNodeLockedBillboards" />).</summary>
    public BlendNodeLockedBillboardManifest? NodeLockedBillboard { get; init; }
}

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     A PSX object entry (36 bytes). Contains world-space position and mesh index.
/// </summary>
public sealed class PsxMeshObject
{
    /// <summary>
    ///     Item flag bit 1 (0x02) = character ("Super"). The game uses this to select
    ///     M3dAsm_TransformAndOutcodeSuperVertices (which divides vertices by 16)
    ///     vs M3dAsm_TransformAndOutcodeItemVertices (no division).
    /// </summary>
    public uint Flags { get; init; }
    public int RawX { get; init; }
    public int RawY { get; init; }
    public int RawZ { get; init; }

    /// <summary>Index of the mesh this object places.</summary>
    public ushort MeshIndex { get; init; }

    // The park renderer reads the signed bytes at +18/+1A and, in THPS2, +19.
    internal sbyte FirstDepthBias { get; init; }
    internal sbyte SecondDepthBias { get; init; }
    internal sbyte ThirdDepthBias { get; init; }

    public int ParentIndex { get; set; } = -1;

    public float X(float translationDivisor)
    {
        return RawX / (4096f * translationDivisor);
    }

    public float Y(float translationDivisor)
    {
        return RawY / (4096f * translationDivisor);
    }

    public float Z(float translationDivisor)
    {
        return RawZ / (4096f * translationDivisor);
    }
}

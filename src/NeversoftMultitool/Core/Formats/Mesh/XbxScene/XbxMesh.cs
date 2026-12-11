using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Mesh within a sector: bounding volume, material reference, per-mesh vertex buffer,
///     and triangle strip index buffer. THUG2 uses per-mesh interleaved vertices.
/// </summary>
public sealed class XbxMesh
{
    // Bounding volumes
    public Vector3 BsphereCenter { get; init; }
    public float BsphereRadius { get; init; }
    public Vector3 BboxMin { get; init; }
    public Vector3 BboxMax { get; init; }

    public uint MeshFlags { get; init; }
    public uint MaterialChecksum { get; init; }

    // Per-mesh vertex data (from LOD 0 vertex buffer)
    public required XbxVertex[] Vertices { get; init; }

    /// <summary>Authored texture coordinates after UV0, in the same compact vertex order.</summary>
    public Vector2[][] ExtraTexCoords { get; init; } = [];

    /// <summary>Original GX NBT3 operands when present, with null slots for vertices without a complete basis.</summary>
    internal NgcWiiNormalBasis?[]? WiiNormalBasis { get; init; }

    /// <summary>Raw physical attribute pairs retained for the verified Proving Ground PS3 skin layout.</summary>
    internal ProvingGroundPs3SkinAttributes? ProvingGroundPs3SkinAttributes { get; init; }

    /// <summary>Original uniform binormal and normal for the qualified non-ripple PS3 water draw.</summary>
    internal P8Ps3WaterBasis? P8Ps3WaterBasis { get; init; }

    /// <summary>Original rigid vertex declarations: two bits per UV slot, including holes.</summary>
    public ushort? P8Ps3UvDeclarations { get; init; }
    public ushort? ProvingGroundPs3UvDeclarations { get; init; }
    public ushort? P8XenUvDeclarations { get; init; }

    /// <summary>The original second position shared by a Proving Ground Xbox 360 billboard quad.</summary>
    internal Vector3? ProvingGroundBillboardPivot { get; init; }
    internal ProvingGroundXenTerrainDraw? ProvingGroundXenTerrainDraw { get; set; }

    /// <summary>Face indices from LOD 0 (degenerate triangle strip or pre-triangulated).</summary>
    public required ushort[] FaceIndices { get; init; }

    /// <summary>
    ///     Number of native position/weight batches consumed for this mesh when
    ///     the source format exposes them. Zero for ordinary interleaved meshes.
    /// </summary>
    public int SourceVertexBatchCount { get; init; }

    /// <summary>True if FaceIndices are pre-triangulated (every 3 = one triangle). THAW format.</summary>
    public bool IsPreTriangulated { get; init; }

    /// <summary>Triangle count from the highest-detail LOD.</summary>
    public int TriangleCount
    {
        get
        {
            if (FaceIndices.Length < 3)
            {
                return 0;
            }

            if (IsPreTriangulated)
            {
                return FaceIndices.Length / 3;
            }

            var count = 0;
            for (var i = 2; i < FaceIndices.Length; i++)
            {
                if (FaceIndices[i - 2] != FaceIndices[i - 1] &&
                    FaceIndices[i - 1] != FaceIndices[i] &&
                    FaceIndices[i - 2] != FaceIndices[i])
                {
                    count++;
                }
            }

            return count;
        }
    }
}

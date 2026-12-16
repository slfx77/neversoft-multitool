using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

/// <summary>
///     Individual mesh with material reference and vertex data.
///     Triangle strips are encoded via ADC bits in vertex data — no separate index array.
///     Vertices are always per-mesh (all game versions).
/// </summary>
public sealed class Ps2Mesh
{
    public uint Checksum { get; init; }
    public uint MaterialChecksum { get; init; }
    public Ps2MeshFlags MeshFlags { get; init; }
    public Vector4 BoundingSphere { get; init; }
    public bool StartsOnOddOutputSlot { get; init; }

    /// <summary>The layer of the material this mesh draws, from 0. Stored since Underground.</summary>
    public int Pass { get; init; }

    /// <summary>The checksum of the name scripts call the material by, or 0 in older files. Stored since Underground.</summary>
    public uint MaterialName { get; init; }
    public required Ps2Vertex[] Vertices { get; init; }

    /// <summary>The same mesh at another place.</summary>
    /// <param name="place">Where its origin goes and how it is turned.</param>
    internal Ps2Mesh MovedTo(Matrix4x4 place)
    {
        var centre = Vector3.Transform(BoundingSphere.AsVector3(), place);
        return new Ps2Mesh
        {
            Checksum = Checksum,
            MaterialChecksum = MaterialChecksum,
            MeshFlags = MeshFlags,
            BoundingSphere = new Vector4(centre, BoundingSphere.W),
            StartsOnOddOutputSlot = StartsOnOddOutputSlot,
            Pass = Pass,
            MaterialName = MaterialName,
            Vertices = Ps2MdlPlacementResolver.ApplyPlacement(Vertices, place)
        };
    }
}

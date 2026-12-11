using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
/// Original Xbox 360 shader inputs for Project 8 (v3) and Proving Ground (v4).
/// Each game supplies the diffuse sampler and color from its own material profile.
/// </summary>
public sealed record NextGenXenMaterialInfo(
    uint ShaderChecksum,
    IReadOnlyList<uint> TextureChecksums,
    IReadOnlyList<Vector4> VertexProperties,
    IReadOnlyList<Vector4> PixelProperties,
    IReadOnlyList<uint> RenderState,
    int? DiffuseTextureIndex)
{
    /// <summary>Alpha reference byte at +0xE8 of a Proving Ground v4 material.</summary>
    public byte? ProvingGroundAlphaReference { get; init; }

    /// <summary>Original group byte at +0xE9 of a Proving Ground v4 terrain material.</summary>
    internal byte? ProvingGroundOrderGroup { get; init; }
}

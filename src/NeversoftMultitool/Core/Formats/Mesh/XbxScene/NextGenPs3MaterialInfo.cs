using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Original PS3 skin or park shader inputs. Only the named diffuse sampler and material
///     color of supported templates are projected into the portable base pass.
///     Normal/specular maps, CAS layers and packed render state remain source data;
///     these are not legacy Xbox blend flags or a console shader implementation.
/// </summary>
public sealed record NextGenPs3MaterialInfo(
    uint ShaderChecksum,
    IReadOnlyList<uint> TextureChecksums,
    IReadOnlyList<Vector4> VertexProperties,
    IReadOnlyList<Vector4> PixelProperties,
    IReadOnlyList<uint> RenderState,
    int? DiffuseTextureIndex)
{
    internal ProvingGroundPs3WaterInputs? ProvingGroundWater => ProvingGroundPs3WaterInputs.From(this);

    /// <summary>Alpha reference byte at +0xE8 of a Proving Ground v4 material.</summary>
    public byte? ProvingGroundAlphaReference { get; init; }
}

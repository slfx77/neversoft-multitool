using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
/// Original Project 8 Xbox 360 shader inputs. Only source-proven diffuse sampler/color roles enter
/// the portable pass. The default SkinShader also supplies the portable alpha test and blend state.
/// </summary>
public sealed record NextGenXenMaterialInfo(
    uint ShaderChecksum,
    IReadOnlyList<uint> TextureChecksums,
    IReadOnlyList<Vector4> VertexProperties,
    IReadOnlyList<Vector4> PixelProperties,
    IReadOnlyList<uint> RenderState,
    int? DiffuseTextureIndex);

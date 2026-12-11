using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class RenderMaterial
{
    internal P8XenParkVertexColorInputs? P8XenVertexColor { get; set; }
    internal ProvingGroundPs3WaterSource? ProvingGroundWater { get; set; }
    internal ProvingGroundPs3SkinLayers? ProvingGroundSkinLayers { get; set; }
    internal SceneSampler? AuthoredDiffuseSampler { get; set; }

    /// <summary>The PS1 blend equation and GPU texture of a semi-transparent face group, kept beside the portable bake.</summary>
    internal PsxMaterialBlend? PsxBlend { get; set; }
    public required string Name { get; init; }
    public Vector4 BaseColor { get; set; } = Vector4.One;
    public int? TextureIndex { get; set; }
    public ModelAlphaMode AlphaMode { get; set; } = ModelAlphaMode.Opaque;
    public float AlphaCutoff { get; set; } = 0.5f;
    public bool DoubleSided { get; set; } = true;
    public bool Unlit { get; set; } = true;
    public List<NativeRenderMetadata> NativeMetadata { get; } = [];

    /// <summary>
    ///     Returns a copy that samples another texture slot. Every other value, including the native metadata list, is
    ///     shared with this material.
    /// </summary>
    internal RenderMaterial WithTextureIndex(int? textureIndex)
    {
        var copy = (RenderMaterial)MemberwiseClone();
        copy.TextureIndex = textureIndex;
        return copy;
    }
}

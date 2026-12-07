using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class RenderMaterial
{
    internal P8XenParkVertexColorInputs? P8XenVertexColor { get; set; }
    internal ProvingGroundPs3WaterSource? ProvingGroundWater { get; set; }
    internal ProvingGroundPs3SkinLayers? ProvingGroundSkinLayers { get; set; }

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
}

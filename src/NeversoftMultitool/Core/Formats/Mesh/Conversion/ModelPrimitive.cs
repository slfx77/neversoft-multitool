using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class ModelPrimitive
{
    private int _materialIndex = -1;
    private ModelSkinBinding? _skin;

    public required string Name { get; init; }
    public int MaterialIndex
    {
        get => _materialIndex;
        init => _materialIndex = value;
    }
    public ModelPrimitiveTopology Topology { get; init; } = ModelPrimitiveTopology.Triangles;
    public required ModelVertex[] Vertices { get; init; }
    /// <summary>Authored second UV set, in the same vertex order as the primary UVs.</summary>
    public Vector2[]? SecondaryTexCoords { get; init; }
    internal WiiFourLayerUvs? WiiFourLayerUvs { get; set; }
    internal WiiGxBasisGeometry? WiiGxBasis { get; set; }
    /// <summary>Physical source vertex attributes whose placement is not represented by a standard model field.</summary>
    internal IReadOnlyList<SceneAttributeStream> NativeVertexAttributes { get; set; } = [];
    internal P8Ps3TerrainLighting? P8Ps3TerrainLighting { get; set; }
    internal P8Ps3Wibbler? P8Ps3Wibbler { get; set; }
    public required int[] Indices { get; init; }
    /// <summary>Normals were derived from the primitive's source winding.</summary>
    internal bool HasGeneratedFaceNormals { get; init; }
    /// <summary>Original signed 1.9 GX NORMAL operands, in point order. A missing register is -1.</summary>
    internal int[]? NdsNormalWords { get; set; }
    internal uint[]? NdsPolygonOrdinals { get; set; }
    /// <summary>Skeleton index of the joint active when GX latched each NORMAL, in point order.</summary>
    internal int[]? NdsNormalJoints { get; set; }
    public ModelSkinBinding? Skin
    {
        get => _skin;
        init => _skin = value;
    }

    /// <summary>
    ///     Optional morph targets, in the order a <see cref="ModelMorphChannel" />'s
    ///     weights address them. Every primitive of a morphing mesh must carry the
    ///     same number of targets, since glTF weights apply mesh-wide.
    /// </summary>
    public IReadOnlyList<ModelMorphTarget>? MorphTargets { get; init; }

    public List<NativeRenderMetadata> NativeMetadata { get; } = [];
    internal ProvingGroundXenTerrainDraw? ProvingGroundXenTerrainDraw { get; set; }
    public int TriangleCount => Topology == ModelPrimitiveTopology.Triangles ? Indices.Length / 3 : 0;

    /// <summary>Rebinds a draw while retaining its geometry and source attributes.</summary>
    internal ModelPrimitive WithMaterialIndex(int materialIndex)
    {
        var draw = (ModelPrimitive)MemberwiseClone();
        draw._materialIndex = materialIndex;
        return draw;
    }

    /// <summary>Rebinds a draw to another skin while retaining its geometry, material and source attributes.</summary>
    internal ModelPrimitive WithSkin(ModelSkinBinding? skin)
    {
        var draw = (ModelPrimitive)MemberwiseClone();
        draw._skin = skin;
        return draw;
    }
}

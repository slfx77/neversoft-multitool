namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class ModelDocument
{
    public required string Name { get; init; }

    /// <summary>Keep supplied hard edges instead of smoothing coincident positions during GLB export.</summary>
    public bool PreserveVertexNormals { get; init; }

    public ModelSourceKind SourceKind { get; init; } = ModelSourceKind.Generic;
    public List<ModelScene> Scenes { get; } = [];
    public List<ModelNode> Nodes { get; } = [];
    public List<ModelMesh> Meshes { get; } = [];
    public List<ModelSkeleton> Skeletons { get; } = [];
    public List<ModelPerspectiveCamera> PerspectiveCameras { get; } = [];
    public List<ModelAnimation> Animations { get; } = [];
    public List<RenderMaterial> Materials { get; } = [];
    public List<ModelTexture> Textures { get; } = [];
    public List<NativeRenderMetadata> NativeMetadata { get; } = [];
    public List<ModelVisibilityGroup> VisibilityGroups { get; } = [];
    public ModelNativeSource? NativeSource { get; init; }
    public int TriangleCount { get; set; }

    public static ModelDocument CreateNative(
        string name,
        ModelSourceKind sourceKind,
        ModelNativeSource nativeSource,
        int triangleCount = 0)
    {
        return new ModelDocument
        {
            Name = name,
            SourceKind = sourceKind,
            NativeSource = nativeSource,
            TriangleCount = triangleCount
        };
    }
}

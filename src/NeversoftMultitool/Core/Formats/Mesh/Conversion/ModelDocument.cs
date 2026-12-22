using Slfx77.Multitool.Core.Workflows;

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

    /// <summary>Counts the textures that the load adds, or null when nobody shows them.</summary>
    internal LoadTally? TextureTally { get; private set; }

    private LoadTally? MeshTally { get; set; }

    /// <summary>Lets the window's status line show how far this load is.</summary>
    /// <param name="request">The request, which has the counts to add to.</param>
    /// <returns>This document.</returns>
    internal ModelDocument CountInto(MeshImportRequest request)
    {
        (MeshTally, TextureTally) = (request.Meshes, request.Textures);
        return this;
    }

    /// <summary>Goes through the meshes of a scene, each of which is counted once the loop is done with it.</summary>
    /// <param name="meshes">The meshes.</param>
    /// <param name="counts">Which of them count, or null when all do.</param>
    internal IEnumerable<T> Counted<T>(IReadOnlyCollection<T> meshes, Func<T, bool>? counts = null)
    {
        MeshTally?.AddTotal(counts is null ? meshes.Count : meshes.Count(counts));
        foreach (var mesh in meshes)
        {
            yield return mesh;
            if (counts?.Invoke(mesh) != false)
            {
                MeshTally?.Add();
            }
        }
    }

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

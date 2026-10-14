namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains one complete non-native BinMesh declaration in its original batch and index order.</summary>
public sealed class RwBinMesh
{
    /// <summary>Creates parser-owned immutable topology after the complete payload has been validated.</summary>
    internal RwBinMesh(uint flags, int totalIndexCount, RwBinMeshBatch[] meshes)
    {
        Flags = flags;
        TotalIndexCount = totalIndexCount;
        Meshes = Array.AsReadOnly(meshes);
    }

    /// <summary>Gets the original topology flag: zero for triangle lists, one for triangle strips.</summary>
    public uint Flags { get; }

    /// <summary>Gets the original total index count, including strip-joining degenerate indices.</summary>
    public int TotalIndexCount { get; }

    /// <summary>Gets the original ordered material batches, without merging repeated materials.</summary>
    public IReadOnlyList<RwBinMeshBatch> Meshes { get; }
}

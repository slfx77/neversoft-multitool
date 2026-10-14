namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains one BinMesh material occurrence and its original index sequence.</summary>
public sealed class RwBinMeshBatch
{
    /// <summary>Takes exclusive ownership of the parser's completed index array.</summary>
    internal RwBinMeshBatch(int materialIndex, int[] indices)
    {
        MaterialIndex = materialIndex;
        Indices = Array.AsReadOnly(indices);
    }

    /// <summary>Gets the original geometry-local material index.</summary>
    public int MaterialIndex { get; }

    /// <summary>Gets original vertex indices, including degenerates that affect strip parity.</summary>
    public IReadOnlyList<int> Indices { get; }
}

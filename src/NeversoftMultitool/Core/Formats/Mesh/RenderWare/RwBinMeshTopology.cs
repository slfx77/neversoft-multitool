using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Matches every drawn BinMesh triangle occurrence to original geometry without losing winding or material identity.</summary>
internal static class RwBinMeshTopology
{
    private const string Mismatch = "DFF BinMesh topology or material occurrences differ from the original geometry.";

    /// <summary>Maps source-ordered nondegenerate corners to original triangle corners, retaining repeated triangle multiplicity.</summary>
    /// <param name="geometry">Original geometry with a retained BinMesh declaration.</param>
    /// <param name="corners">One original-corner map per source batch, or null on refusal.</param>
    /// <param name="unsupportedReason">A compatibility reason, or null when the complete topology matches.</param>
    /// <param name="cancellationToken">Cancels every source triangle and strip/list step before publication.</param>
    /// <returns>Whether every oriented triangle and material occurrence has an exact counterpart.</returns>
    internal static bool TryMap(RwGeometry geometry, [NotNullWhen(true)] out int[][]? corners,
        out string? unsupportedReason, CancellationToken cancellationToken = default)
    {
        corners = null;
        unsupportedReason = Mismatch;
        cancellationToken.ThrowIfCancellationRequested();
        if (geometry.SourceBinMesh is not { } source || geometry.Triangles.Length > int.MaxValue / 3)
        {
            return false;
        }
        var occurrences = new Dictionary<(int Material, int A, int B, int C), Queue<int>>();
        if (!ReadOriginal(geometry, occurrences, out var remaining, cancellationToken))
        {
            return false;
        }
        var mapped = new int[source.Meshes.Count][];
        for (var batch = 0; batch < source.Meshes.Count; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = source.Meshes[batch];
            if ((uint)mesh.MaterialIndex >= (uint)geometry.Materials.Length ||
                !MapBatch(geometry, source.Flags, mesh, occurrences, out var batchCorners, cancellationToken))
            {
                return false;
            }
            mapped[batch] = batchCorners;
            remaining -= batchCorners.Length / 3;
        }
        if (remaining != 0)
        {
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        corners = mapped;
        unsupportedReason = null;
        return true;
    }

    /// <summary>Indexes original oriented triangle occurrences, excluding only repeated-index degenerates.</summary>
    private static bool ReadOriginal(RwGeometry geometry,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences, out int count,
        CancellationToken cancellationToken)
    {
        count = 0;
        for (var index = 0; index < geometry.Triangles.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var triangle = geometry.Triangles[index];
            if ((uint)triangle.MaterialIndex >= (uint)geometry.Materials.Length ||
                (uint)triangle.V0 >= (uint)geometry.Vertices.Length || (uint)triangle.V1 >= (uint)geometry.Vertices.Length ||
                (uint)triangle.V2 >= (uint)geometry.Vertices.Length)
            {
                return false;
            }
            if (Degenerate(triangle.V0, triangle.V1, triangle.V2))
            {
                continue;
            }
            var key = Key(triangle.MaterialIndex, triangle.V0, triangle.V1, triangle.V2);
            if (!occurrences.TryGetValue(key, out var queue))
            {
                queue = new Queue<int>();
                occurrences.Add(key, queue);
            }
            queue.Enqueue(index);
            count++;
        }
        return true;
    }

    /// <summary>Consumes list triplets or parity-correct strip steps; degenerates still advance strip parity.</summary>
    private static bool MapBatch(RwGeometry geometry, uint flags, RwBinMeshBatch mesh,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences,
        [NotNullWhen(true)] out int[]? mapped, CancellationToken cancellationToken)
    {
        mapped = null;
        foreach (var index in mesh.Indices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)geometry.Vertices.Length)
            {
                return false;
            }
        }
        var result = new List<int>();
        var step = flags == 0 ? 3 : 1;
        for (var index = 2; index < mesh.Indices.Count; index += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AddTriangle(geometry, ReadTriangle(mesh, flags, index), occurrences, result))
            {
                return false;
            }
        }
        mapped = result.ToArray();
        return true;
    }

    /// <summary>Decodes one conventional list or strip step without resetting parity at degenerate windows.</summary>
    private static RwTriangle ReadTriangle(RwBinMeshBatch mesh, uint flags, int index)
    {
        var swap = flags == 1 && (index & 1) != 0;
        return new RwTriangle(mesh.Indices[index - (swap ? 1 : 2)], mesh.Indices[index - (swap ? 2 : 1)],
            mesh.Indices[index], mesh.MaterialIndex);
    }

    /// <summary>Consumes exactly one matching original occurrence and preserves its cyclic source corner order.</summary>
    private static bool AddTriangle(RwGeometry geometry, RwTriangle source,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences, List<int> result)
    {
        if (Degenerate(source.V0, source.V1, source.V2))
        {
            return true;
        }
        if (!occurrences.TryGetValue(Key(source.MaterialIndex, source.V0, source.V1, source.V2), out var queue) ||
            !queue.TryDequeue(out var original))
        {
            return false;
        }
        var triangle = geometry.Triangles[original];
        var rotation = 0;
        if (triangle.V0 != source.V0)
        {
            rotation = triangle.V1 == source.V0 ? 1 : 2;
        }
        result.Add(original * 3 + rotation);
        result.Add(original * 3 + (rotation + 1) % 3);
        result.Add(original * 3 + (rotation + 2) % 3);
        return true;
    }

    /// <summary>Uses cyclic rotation only, so an opposite winding never shares an occurrence key.</summary>
    private static (int Material, int A, int B, int C) Key(int material, int a, int b, int c)
    {
        if (a < b && a < c)
        {
            return (material, a, b, c);
        }
        return b < c ? (material, b, c, a) : (material, c, a, b);
    }

    /// <summary>Identifies zero-area repeated-index strip connectors without treating arbitrary collinear geometry as disposable.</summary>
    private static bool Degenerate(int a, int b, int c) => a == b || b == c || c == a;
}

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
        out string? unsupportedReason, CancellationToken cancellationToken = default) =>
        TryMap(geometry, out corners, out unsupportedReason, false, cancellationToken);

    /// <summary>Maps source-ordered corners under an explicitly admitted winding authority, retaining material and occurrence identity.</summary>
    /// <param name="geometry">Original geometry with a retained BinMesh declaration.</param>
    /// <param name="corners">One original-corner map per source batch, or null on refusal.</param>
    /// <param name="unsupportedReason">A compatibility reason, or null when the complete topology matches.</param>
    /// <param name="sourceWindingAuthority">Uses the original draw stream's winding only for an independently admitted native source program.
    /// Material, vertex identity and repeated occurrence counts must still match exactly.</param>
    /// <param name="cancellationToken">Cancels every source triangle and strip/list step before publication.</param>
    /// <returns>Whether every triangle/material occurrence has an exact counterpart under the explicit winding authority.</returns>
    internal static bool TryMap(RwGeometry geometry, [NotNullWhen(true)] out int[][]? corners,
        out string? unsupportedReason, bool sourceWindingAuthority, CancellationToken cancellationToken)
    {
        var mesh = new SourceGeometry(geometry.Triangles, geometry.Vertices.Length, geometry.Materials.Length);
        if (TryMap(mesh, geometry.SourceBinMesh, out corners, sourceWindingAuthority, cancellationToken))
        {
            unsupportedReason = null;
            return true;
        }
        unsupportedReason = Mismatch;
        return false;
    }

    /// <summary>Matches a world sector against its draw stream, whose strip/list commands determine winding.</summary>
    internal static bool TryMap(RwBspSection sector, int materialCount, [NotNullWhen(true)] out int[][]? corners,
        CancellationToken cancellationToken) =>
        TryMap(new SourceGeometry(sector.Triangles, sector.Vertices.Length, materialCount), sector.SourceBinMesh,
            out corners, true, cancellationToken);

    private readonly record struct SourceGeometry(RwTriangle[] Triangles, int VertexCount, int MaterialCount);

    private static bool TryMap(SourceGeometry geometry, RwBinMesh? source, [NotNullWhen(true)] out int[][]? corners,
        bool sourceWindingAuthority, CancellationToken cancellationToken)
    {
        corners = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (source is null || geometry.Triangles.Length > int.MaxValue / 3)
        {
            return false;
        }
        var occurrences = new Dictionary<(int Material, int A, int B, int C), Queue<int>>();
        if (!ReadOriginal(geometry, occurrences, out var remaining, sourceWindingAuthority, cancellationToken))
        {
            return false;
        }
        var mapped = new int[source.Meshes.Count][];
        for (var batch = 0; batch < source.Meshes.Count; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = source.Meshes[batch];
            if ((uint)mesh.MaterialIndex >= (uint)geometry.MaterialCount ||
                !MapBatch(geometry, source.Flags, mesh, occurrences, out var batchCorners, sourceWindingAuthority, cancellationToken))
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
        return true;
    }

    /// <summary>Indexes original triangle occurrences under the explicit winding authority, excluding only repeated-index degenerates.</summary>
    private static bool ReadOriginal(SourceGeometry geometry,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences, out int count,
        bool sourceWindingAuthority, CancellationToken cancellationToken)
    {
        count = 0;
        for (var index = 0; index < geometry.Triangles.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var triangle = geometry.Triangles[index];
            if ((uint)triangle.MaterialIndex >= (uint)geometry.MaterialCount ||
                (uint)triangle.V0 >= (uint)geometry.VertexCount || (uint)triangle.V1 >= (uint)geometry.VertexCount ||
                (uint)triangle.V2 >= (uint)geometry.VertexCount)
            {
                return false;
            }
            if (Degenerate(triangle.V0, triangle.V1, triangle.V2))
            {
                continue;
            }
            var key = Key(triangle.MaterialIndex, triangle.V0, triangle.V1, triangle.V2, sourceWindingAuthority);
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
    private static bool MapBatch(SourceGeometry geometry, uint flags, RwBinMeshBatch mesh,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences,
        [NotNullWhen(true)] out int[]? mapped, bool sourceWindingAuthority, CancellationToken cancellationToken)
    {
        mapped = null;
        foreach (var index in mesh.Indices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)index >= (uint)geometry.VertexCount)
            {
                return false;
            }
        }
        var result = new List<int>();
        var step = flags == 0 ? 3 : 1;
        for (var index = 2; index < mesh.Indices.Count; index += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AddTriangle(geometry, ReadTriangle(mesh, flags, index), occurrences, result, sourceWindingAuthority))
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

    /// <summary>Consumes exactly one matching original occurrence and maps every authored stream corner by original vertex identity.</summary>
    private static bool AddTriangle(SourceGeometry geometry, RwTriangle source,
        Dictionary<(int Material, int A, int B, int C), Queue<int>> occurrences, List<int> result, bool sourceWindingAuthority)
    {
        if (Degenerate(source.V0, source.V1, source.V2))
        {
            return true;
        }
        if (!occurrences.TryGetValue(Key(source.MaterialIndex, source.V0, source.V1, source.V2, sourceWindingAuthority), out var queue) ||
            !queue.TryDequeue(out var original))
        {
            return false;
        }
        var triangle = geometry.Triangles[original];
        result.Add(original * 3 + Corner(triangle, source.V0));
        result.Add(original * 3 + Corner(triangle, source.V1));
        result.Add(original * 3 + Corner(triangle, source.V2));
        return true;
    }

    /// <summary>Ordinary matching permits only cyclic rotation; an explicit native draw stream may own winding while retaining identity and multiplicity.</summary>
    private static (int Material, int A, int B, int C) Key(int material, int a, int b, int c, bool sourceWindingAuthority)
    {
        if (sourceWindingAuthority)
        {
            if (a > b) { (a, b) = (b, a); }
            if (b > c) { (b, c) = (c, b); }
            if (a > b) { (a, b) = (b, a); }
            return (material, a, b, c);
        }
        if (a < b && a < c)
        {
            return (material, a, b, c);
        }
        return b < c ? (material, b, c, a) : (material, c, a, b);
    }

    /// <summary>Finds the exact original corner after occurrence matching; no attributes are merged by position.</summary>
    private static int Corner(RwTriangle triangle, int vertex)
    {
        if (triangle.V0 == vertex)
        {
            return 0;
        }
        return triangle.V1 == vertex ? 1 : 2;
    }

    /// <summary>Identifies zero-area repeated-index strip connectors without treating arbitrary collinear geometry as disposable.</summary>
    private static bool Degenerate(int a, int b, int c) => a == b || b == c || c == a;
}

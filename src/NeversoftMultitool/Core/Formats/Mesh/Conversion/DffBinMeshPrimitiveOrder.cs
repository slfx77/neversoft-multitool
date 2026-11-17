using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves admitted BinMesh draw and corner order using the existing prepared vertices, normals and skin slots.</summary>
internal static class DffBinMeshPrimitiveOrder
{
    private const string Unsupported = "DFF BinMesh draw order requires complete original prepared corners and distinct material batches.";

    /// <summary>Creates per-mesh source-order primitive/index maps without changing the compatibility document.</summary>
    /// <param name="document">The admitted DFF document with its retained source.</param>
    /// <param name="skinned">Whether the existing writer combined atomic groups into its single skinned mesh.</param>
    /// <param name="orders">Source order for every mesh, or null when no BinMesh is present or admission fails.</param>
    /// <param name="unsupportedReason">A complete refusal reason, or null.</param>
    /// <param name="cancellationToken">Cancels matching and copying before publication.</param>
    /// <param name="validateWithoutBinMesh">Also verifies the original prepared corner/material correspondence for export when no BinMesh exists.</param>
    /// <param name="sourceOpaqueProgram">An admitted PS2 program owns original stream winding and writes source color with zero-alpha rejection,
    /// irrespective of compatibility winding or blend approximation. Every source vertex/material occurrence must still agree.</param>
    /// <returns>Whether source draw order can be represented without changing any source surface semantics.</returns>
    internal static bool TryCreate(ModelDocument document, bool skinned,
        out (int PrimitiveIndex, int[] Indices)[][]? orders, out string? unsupportedReason,
        CancellationToken cancellationToken, bool validateWithoutBinMesh = false, bool sourceOpaqueProgram = false)
    {
        orders = null;
        unsupportedReason = null;
        cancellationToken.ThrowIfCancellationRequested();
        var source = ((RenderWareDffNativeSource)document.NativeSource!).Clump;
        var hasBinMesh = source.Geometries.Any(static geometry => geometry.SourceBinMesh is not null);
        if (!hasBinMesh && !validateWithoutBinMesh)
        {
            return true;
        }
        var materialOffsets = MaterialOffsets(source, cancellationToken);
        var result = new List<(int PrimitiveIndex, int[] Indices)>[document.Meshes.Count];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = [];
        }
        var meshIndex = 0;
        var firstPrimitive = 0;
        foreach (var geometryIndex in source.Atomics.Select(static atomic => atomic.GeometryIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var geometry = source.Geometries[geometryIndex];
            if (geometry.Triangles.Length == 0)
            {
                continue;
            }
            if ((uint)meshIndex >= (uint)document.Meshes.Count ||
                !TryCreateGeometry(geometry, document.Meshes[meshIndex], firstPrimitive, materialOffsets[geometryIndex],
                    out var geometryOrder, sourceOpaqueProgram, cancellationToken))
            {
                unsupportedReason = Unsupported;
                return false;
            }
            result[meshIndex].AddRange(geometryOrder);
            if (skinned)
            {
                firstPrimitive += geometryOrder.Length;
            }
            else
            {
                meshIndex++;
            }
        }
        for (var index = 0; index < result.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result[index].Count != document.Meshes[index].Primitives.Count)
            {
                unsupportedReason = Unsupported;
                return false;
            }
        }
        if (hasBinMesh && !sourceOpaqueProgram && RequiresUnsupportedBlendOrder(document, result, cancellationToken))
        {
            unsupportedReason = "DFF BinMesh authored draw order across blended surfaces retains compatibility.";
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        orders = result.Select(static order => order.ToArray()).ToArray();
        return true;
    }

    /// <summary>Matches each source batch to the exact prepared material occurrence and maps its original corner order.</summary>
    private static bool TryCreateGeometry(RwGeometry geometry, ModelMesh mesh, int firstPrimitive, int materialOffset,
        [NotNullWhen(true)] out (int PrimitiveIndex, int[] Indices)[]? order, bool sourceWindingAuthority,
        CancellationToken cancellationToken)
    {
        order = null;
        if (!TryPreparedCorners(geometry, mesh, firstPrimitive, materialOffset, out var prepared, cancellationToken))
        {
            return false;
        }
        if (geometry.SourceBinMesh is not { } binMesh)
        {
            order = Enumerable.Range(firstPrimitive, prepared.Primitives.Count)
                .Select(index => (index, mesh.Primitives[index].Indices)).ToArray();
            return true;
        }
        if (!RwBinMeshTopology.TryMap(geometry, out var sourceCorners, out _, sourceWindingAuthority, cancellationToken))
        {
            return false;
        }
        var result = new List<(int PrimitiveIndex, int[] Indices)>();
        var usedMaterials = new HashSet<int>();
        for (var batch = 0; batch < binMesh.Meshes.Count; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var material = binMesh.Meshes[batch].MaterialIndex;
            if (sourceCorners[batch].Length == 0)
            {
                continue;
            }
            if (!usedMaterials.Add(material) || !prepared.Primitives.TryGetValue(material, out var primitiveIndex) ||
                !TryCopyIndices(sourceCorners[batch], prepared.Corners, out var indices, cancellationToken))
            {
                return false;
            }
            result.Add((primitiveIndex, indices));
        }
        if (usedMaterials.Count != prepared.Primitives.Count)
        {
            return false;
        }
        order = result.ToArray();
        return true;
    }

    /// <summary>Proves the writer's group/corner correspondence before any source topology can index prepared arrays.</summary>
    private static bool TryPreparedCorners(RwGeometry geometry, ModelMesh mesh, int firstPrimitive, int materialOffset,
        out (Dictionary<int, int> Primitives, int[] Corners) prepared, CancellationToken cancellationToken)
    {
        prepared = default;
        if (geometry.Triangles.Length > int.MaxValue / 3)
        {
            return false;
        }
        var corners = new int[geometry.Triangles.Length * 3];
        Array.Fill(corners, -1);
        var primitives = new Dictionary<int, int>();
        var groups = Enumerable.Range(0, geometry.Triangles.Length).GroupBy(index =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return geometry.Triangles[index].MaterialIndex;
        });
        var primitiveIndex = firstPrimitive;
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)group.Key >= (uint)geometry.Materials.Length || (uint)primitiveIndex >= (uint)mesh.Primitives.Count)
            {
                return false;
            }
            var primitive = mesh.Primitives[primitiveIndex];
            if (primitive.MaterialIndex != materialOffset + group.Key ||
                !MatchPreparedGroup(geometry, group, primitive, corners, cancellationToken))
            {
                return false;
            }
            primitives.Add(group.Key, primitiveIndex++);
        }
        prepared = (primitives, corners);
        return true;
    }

    /// <summary>Matches every surviving writer corner while retaining its existing geometric-degenerate filtering policy.</summary>
    private static bool MatchPreparedGroup(RwGeometry geometry, IEnumerable<int> triangles, ModelPrimitive primitive,
        int[] corners, CancellationToken cancellationToken)
    {
        var next = 0;
        foreach (var index in triangles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var triangle = geometry.Triangles[index];
            if ((uint)triangle.V0 >= (uint)geometry.Vertices.Length || (uint)triangle.V1 >= (uint)geometry.Vertices.Length ||
                (uint)triangle.V2 >= (uint)geometry.Vertices.Length)
            {
                return false;
            }
            if (ModelDocumentGeometryAdapter.IsDegenerate(geometry.Vertices[triangle.V0], geometry.Vertices[triangle.V1],
                geometry.Vertices[triangle.V2]))
            {
                continue;
            }
            if (!MatchCorner(geometry, triangle.V0, primitive, next) ||
                !MatchCorner(geometry, triangle.V1, primitive, next + 1) ||
                !MatchCorner(geometry, triangle.V2, primitive, next + 2))
            {
                return false;
            }
            corners[index * 3] = next++;
            corners[index * 3 + 1] = next++;
            corners[index * 3 + 2] = next++;
        }
        return next != 0 && next == primitive.Vertices.Length && next == primitive.Indices.Length;
    }

    /// <summary>Verifies the original vertex attributes, not just equal positions or an assumed sequential array length.</summary>
    private static bool MatchCorner(RwGeometry geometry, int original, ModelPrimitive primitive, int corner)
    {
        if ((uint)corner >= (uint)primitive.Vertices.Length || (uint)corner >= (uint)primitive.Indices.Length ||
            primitive.Indices[corner] != corner)
        {
            return false;
        }
        var normal = geometry.Normals is { } normals && original < normals.Length
            ? ModelDocumentGeometryAdapter.NormalizeOrDefault(normals[original]) : Vector3.UnitY;
        var color = geometry.Colors is { } colors && original < colors.Length ? RwGeometryWriter.ToColor(colors[original]) : Vector4.One;
        var uv = geometry.UVs is { } uvs && original < uvs.Length ? uvs[original] : Vector2.Zero;
        return primitive.Vertices[corner] == new ModelVertex(geometry.Vertices[original], normal, color, uv);
    }

    /// <summary>Maps only proven surviving corners; arbitrary distinct-index zero-area triangles are never silently removed.</summary>
    private static bool TryCopyIndices(int[] sourceCorners, int[] preparedCorners, [NotNullWhen(true)] out int[]? indices,
        CancellationToken cancellationToken)
    {
        indices = null;
        var result = new int[sourceCorners.Length];
        for (var index = 0; index < result.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mapped = preparedCorners[sourceCorners[index]];
            if (mapped < 0)
            {
                return false;
            }
            result[index] = mapped;
        }
        indices = result;
        return true;
    }

    /// <summary>Retains the writer's geometry-major material occurrence indices without resolving materials by names or values.</summary>
    private static int[] MaterialOffsets(RwDffClump source, CancellationToken cancellationToken)
    {
        var offsets = new int[source.Geometries.Length];
        var offset = 0;
        for (var index = 0; index < offsets.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            offsets[index] = offset;
            offset = checked(offset + source.Geometries[index].Materials.Length);
        }
        return offsets;
    }

    /// <summary>Refuses only cross-draw blend ordering; one draw and unused blended materials cannot be reordered by the renderer.</summary>
    private static bool RequiresUnsupportedBlendOrder(ModelDocument document,
        List<(int PrimitiveIndex, int[] Indices)>[] orders, CancellationToken cancellationToken)
    {
        long count = 0;
        var blended = false;
        for (var mesh = 0; mesh < orders.Length; mesh++)
        {
            foreach (var order in orders[mesh])
            {
                cancellationToken.ThrowIfCancellationRequested();
                count++;
                var material = document.Meshes[mesh].Primitives[order.PrimitiveIndex].MaterialIndex;
                blended |= document.Materials[material].AlphaMode == ModelAlphaMode.Blend;
            }
        }
        // The pinned renderer preserves opaque/masked authored order but depth-sorts blended passes.
        return count > 1 && blended;
    }
}

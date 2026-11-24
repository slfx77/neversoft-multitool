namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Projects the surviving AF02 triangle slots in the source BinMesh draw order.</summary>
internal static class Thps3ProDrawGeometry
{
    internal static RwGeometry Prepare(RwGeometry source, RwNeversoftGeometryData metadata, uint mask,
        string label, CancellationToken token, out int[] sourceSlots, out int[] disabledSlots)
    {
        if (source.SourceBinMesh is not { } original ||
            !RwBinMeshTopology.TryMap(source, out var corners, out _, true, token))
        {
            throw new InvalidDataException($"{label} cannot match its BinMesh draw stream to the original triangle slots.");
        }
        var words = metadata.TriangleMasks.Span;
        var disabled = new List<int>();
        if (mask != 0 && !words.IsEmpty)
        {
            for (var slot = 0; slot < words.Length; slot++)
            {
                token.ThrowIfCancellationRequested();
                if ((words[slot] & mask) != 0)
                {
                    disabled.Add(slot);
                }
            }
            if (disabled.Count > 0)
            {
                CheckRepeatedSlots(source.Triangles, words, mask, label, token);
            }
        }

        var slots = new List<int>();
        var triangles = new List<RwTriangle>();
        var batches = new List<RwBinMeshBatch>();
        var drawnMaterials = new HashSet<int>();
        for (var batch = 0; batch < corners.Length; batch++)
        {
            var material = original.Meshes[batch].MaterialIndex;
            var indices = new List<int>(corners[batch].Length);
            for (var index = 0; index < corners[batch].Length; index += 3)
            {
                token.ThrowIfCancellationRequested();
                var slot = corners[batch][index] / 3;
                if (!words.IsEmpty && (words[slot] & mask) != 0)
                {
                    continue;
                }
                var originalFace = source.Triangles[slot];
                var a = Vertex(originalFace, corners[batch][index]);
                var b = Vertex(originalFace, corners[batch][index + 1]);
                var c = Vertex(originalFace, corners[batch][index + 2]);
                indices.Add(a);
                indices.Add(b);
                indices.Add(c);
                triangles.Add(new(a, b, c, material));
                slots.Add(slot);
            }
            if (indices.Count == 0)
            {
                continue;
            }
            if (!drawnMaterials.Add(material))
            {
                // The document writer makes one primitive per material per geometry.
                throw new InvalidDataException($"{label} has multiple visible draw batches for material {material}.");
            }
            batches.Add(new(material, indices.ToArray()));
        }
        sourceSlots = slots.ToArray();
        disabledSlots = disabled.ToArray();
        return new RwGeometry
        {
            Flags = source.Flags, Vertices = source.Vertices, Normals = source.Normals, Colors = source.Colors,
            UVs = source.UVs, BoundingSphere = source.BoundingSphere, Materials = source.Materials,
            Triangles = triangles.ToArray(), SourceMorphTargetCount = source.SourceMorphTargetCount,
            SourceBinMesh = new RwBinMesh(0, checked(3 * triangles.Count), batches.ToArray())
        };
    }

    // Equal triangles can occur more than once in a strip. Its indices cannot identify which
    // original occurrence was hidden if their masks disagree, even when their winding differs.
    private static void CheckRepeatedSlots(RwTriangle[] triangles, ReadOnlySpan<uint> words, uint mask,
        string label, CancellationToken token)
    {
        var occurrences = new Dictionary<(int Material, int A, int B, int C), bool>();
        for (var slot = 0; slot < triangles.Length; slot++)
        {
            token.ThrowIfCancellationRequested();
            var triangle = triangles[slot];
            var (a, b, c) = (triangle.V0, triangle.V1, triangle.V2);
            if (a == b || a == c || b == c)
            {
                continue;
            }
            if (a > b)
            {
                (a, b) = (b, a);
            }
            if (b > c)
            {
                (b, c) = (c, b);
            }
            if (a > b)
            {
                (a, b) = (b, a);
            }
            var key = (triangle.MaterialIndex, a, b, c);
            var hidden = (words[slot] & mask) != 0;
            if (occurrences.TryGetValue(key, out var previous) && previous != hidden)
            {
                throw new InvalidDataException($"{label} has an ambiguous triangle mask at repeated source triangle {slot}.");
            }
            occurrences[key] = hidden;
        }
    }

    private static int Vertex(RwTriangle triangle, int corner) => (corner % 3) switch
    {
        0 => triangle.V0,
        1 => triangle.V1,
        _ => triangle.V2
    };
}

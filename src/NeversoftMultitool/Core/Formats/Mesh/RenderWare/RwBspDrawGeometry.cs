using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>One source BinMesh command plus its corners in draw order. Each corner is 3 * sector triangle + corner
/// within that triangle, preserving the original vertex, both UV sets, packed normal, prelight and collision association.</summary>
internal sealed record RwBspDrawBatch(int SectorIndex, int BatchIndex, RwBspSection Sector, RwBinMeshBatch Source,
    ReadOnlyMemory<int> TriangleCorners)
{
    internal int GetVertexIndex(int drawCorner)
    {
        var corner = TriangleCorners.Span[drawCorner];
        var triangle = Sector.Triangles[corner / 3];
        return (corner % 3) switch { 0 => triangle.V0, 1 => triangle.V1, _ => triangle.V2 };
    }
}

/// <summary>Authored state used by the THPS3 PS2 WORLD submission callbacks.</summary>
internal sealed record RwBspDrawMaterial(int MaterialIndex, ushort Priority, byte Flags)
{
    /// <summary>The retail level loader clears the runtime BinMesh index count for this material.</summary>
    internal bool HiddenAtLoad => IsHiddenAtLoad(Flags);
    internal bool LatePhase => (Flags & 0x08) != 0;
    internal bool MasksDepthWrites => (Flags & 0x10) != 0;

    /// <summary>Whether a material's AF01 pass flags make the loader (SLUS-20013 0x126A1C) clear its draw count, so the
    /// game never draws it. Its triangles still collide.</summary>
    internal static bool IsHiddenAtLoad(byte passFlags) => (passFlags & 0x02) != 0;
}

internal sealed record RwBspMaterialBucket(RwBspDrawMaterial Material, IReadOnlyList<RwBspDrawBatch> Batches);

/// <summary>Prepared geometry for one original world. A camera traversal supplies its sector callbacks per frame.</summary>
internal sealed class RwBspDrawGeometry
{
    private readonly RwBspDrawBatch[][] _sectorBatches;
    private readonly RwBspDrawMaterial[] _materialOrder;
    private readonly RwBspStaticVisibility? _visibility;

    private RwBspDrawGeometry(RwBspDrawBatch[][] sectorBatches, RwBspDrawMaterial[] materialOrder,
        RwBspStaticVisibility? visibility)
    {
        _sectorBatches = sectorBatches;
        _materialOrder = materialOrder;
        _visibility = visibility;
    }

    internal static RwBspDrawGeometry Prepare(RwBspWorld world, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!world.HasIndependentMaterialTable || world.Materials.Length > 1024 ||
            world.DeclaredSectorCount != world.Sections.Length ||
            world.Sections.Sum(sector => (long)sector.Vertices.Length) != world.TotalVertices ||
            world.Sections.Sum(sector => (long)sector.Triangles.Length) != world.TotalTriangles)
        {
            throw new InvalidDataException("World submission requires complete sectors and independently indexed material buckets.");
        }

        var materials = new RwBspDrawMaterial[world.Materials.Length];
        for (var i = 0; i < materials.Length; i++)
        {
            var source = world.Materials[i].NeversoftMaterial;
            if (source is null || (source.PassHeader2 & 0x80) != 0)
            {
                // A sign-extended flag sets runtime bit 0x100, which bypasses the ordinary sector material queue.
                throw new InvalidDataException($"World material {i} lacks an admitted queued AF01 program.");
            }
            materials[i] = new RwBspDrawMaterial(i, unchecked((ushort)source.Header0), source.PassHeader2);
        }

        var sectors = new RwBspDrawBatch[world.Sections.Length][];
        for (var i = 0; i < sectors.Length; i++)
        {
            var sector = world.Sections[i];
            foreach (var point in sector.Vertices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                    throw new InvalidDataException($"World sector {i} contains a nonfinite position.");
            }
            if (sector.MatListWindowBase != 0 || sector.SourceBinMesh is not { } stream ||
                !RwBinMeshTopology.TryMap(sector, materials.Length, out var corners, cancellationToken))
            {
                throw new InvalidDataException($"World sector {i} needs an admitted material window and complete matching BinMesh.");
            }
            var batches = new List<RwBspDrawBatch>(stream.Meshes.Count);
            for (var j = 0; j < stream.Meshes.Count; j++)
            {
                var batch = stream.Meshes[j];
                // 0x126A1C zeros the runtime index count; 0x28F0B0 skips the empty draw. Keep the authored
                // sector, indices, material and collision triangles intact and omit only the draw callback.
                if (!materials[batch.MaterialIndex].HiddenAtLoad && batch.Indices.Count != 0)
                    batches.Add(new RwBspDrawBatch(i, j, sector, batch, corners[j]));
            }
            sectors[i] = batches.ToArray();
        }

        // 17F350 inserts before the first equal priority while 259CC0 enumerates materials in ascending source index.
        // The two enqueue flushes at 28D098/28D0B8 visit that same ordered table with flag 0x08 clear, then set.
        return new RwBspDrawGeometry(sectors, materials.OrderBy(m => m.LatePhase)
            .ThenBy(m => m.Priority).ThenByDescending(m => m.MaterialIndex).ToArray(), world.StaticVisibility);
    }

    /// <summary>Submits the original static sector callbacks for a camera in this world's source coordinates.</summary>
    internal IReadOnlyList<RwBspMaterialBucket> OrderVisibleSectors(CameraFrame camera,
        CancellationToken cancellationToken = default)
    {
        if (_visibility is null)
            throw new NotSupportedException("This WORLD does not declare the supported THPS3 static sector chain.");
        return OrderVisibleSectors(_visibility.VisibleSectors(camera, cancellationToken), cancellationToken);
    }

    /// <summary>Groups the visible sectors' nonempty source commands in original flush order. Each material retains
    /// the FIFO order in which the traversal submitted sectors and the source submitted batches within each sector.</summary>
    internal IReadOnlyList<RwBspMaterialBucket> OrderVisibleSectors(IEnumerable<int> sectorCallbackOrder,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var buckets = new List<RwBspDrawBatch>?[_materialOrder.Length];
        foreach (var index in sectorCallbackOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _sectorBatches.Length);
            foreach (var batch in _sectorBatches[index])
            {
                (buckets[batch.Source.MaterialIndex] ??= []).Add(batch);
            }
        }

        var ordered = new List<RwBspMaterialBucket>();
        foreach (var material in _materialOrder)
        {
            if (buckets[material.MaterialIndex] is { } batches)
            {
                ordered.Add(new RwBspMaterialBucket(material, batches));
            }
        }
        return ordered;
    }
}

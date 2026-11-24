using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Places a THPS2 level's entity records onto the exported collision surface:
///     the named trick gaps and the collectibles, one small marker each.
///     <para>
///         <b>Nothing here is fitted.</b> A record states its world X and Y, and
///         the engine works out the rest — the constructor at <c>0x0801D96C</c> passes
///         the entity's X and Y to the collision height query at <c>0x08023168</c> and
///         stores what comes back as its Z. So a marker sits at the record's own
///         position, at the height this level's own collision surface has there,
///         evaluated at the exact point rather than snapped to a sample grid.
///     </para>
///     <para>
///         The gap names come from the cartridge's gap table
///         (<see cref="GbaGapTable" />), which the gap constructor itself searches, and
///         every gap record in the corpus resolves in it. Markers are grouped by the
///         table's own categories, so the GRIND GAPS group is where the level's rails
///         are — this is a location, not rail geometry: rails are absent from the
///         collision grid, from its cell records and from this table.
///     </para>
///     <para>
///         Default OFF, like the PSX ghost and "What If?" layers: these are
///         annotations over the level, not part of it.
///     </para>
/// </summary>
internal static class GbaLevelEntityMarkers
{
    /// <summary>Visibility-group id for the whole marker layer.</summary>
    public const string GroupId = "gba-level-entities";

    internal const string MeshPrefix = "entity__";

    /// <summary>The marker's half-size in world units.</summary>
    private const double MarkerRadius = 0.35;

    private const double Fixed = 4096.0;

    /// <summary>What the collectible records are, by their type word.</summary>
    private const string CollectibleCategory = "COLLECTIBLES";

    /// <summary>
    ///     Adds the marker meshes, or does nothing when this ROM/level carries no
    ///     entity table.
    /// </summary>
    /// <returns>How many markers were placed.</returns>
    public static int Populate(
        ModelDocument document,
        ReadOnlySpan<byte> rom,
        int trueRecordOffset,
        GbaCollisionSurface.Grid grid,
        int materialIndex,
        double scale,
        bool enabled)
    {
        var entities = GbaLevelEntityTable.TryRead(rom, trueRecordOffset);
        if (entities == null || entities.Count == 0)
        {
            return 0;
        }

        var table = GbaGapTable.Find(rom);
        var byId = GbaGapTable.ByIdOf(table);
        var categories = GbaGapTable.CategoriesOf(table);

        var groups = new Dictionary<string, (List<ModelVertex> Vertices, List<int> Indices)>();
        var placed = 0;
        foreach (var entity in entities)
        {
            var cellX = entity.WorldX / GbaLevelEntityTable.RawUnitsPerCell;
            var cellY = entity.WorldY / GbaLevelEntityTable.RawUnitsPerCell;
            if (cellX < 0 || cellY < 0 || cellX >= grid.Width || cellY >= grid.Height)
            {
                continue;
            }

            // Sub-cell offset, carried into the accessor's own coordinate space.
            var u = entity.WorldX % GbaLevelEntityTable.RawUnitsPerCell
                * GbaCollisionSurface.CellSpan / GbaLevelEntityTable.RawUnitsPerCell;
            var v = entity.WorldY % GbaLevelEntityTable.RawUnitsPerCell
                * GbaCollisionSurface.CellSpan / GbaLevelEntityTable.RawUnitsPerCell;
            var z = grid.HeightAt(rom, cellX, cellY, u, v) / Fixed;

            var category = CollectibleCategory;
            if (entity.IsGap)
            {
                var fallbackCategory = byId.ContainsKey(entity.GapId) ? "OTHER GAPS" : "UNNAMED GAPS";
                category = categories.GetValueOrDefault(entity.GapId) ?? fallbackCategory;
            }

            if (!groups.TryGetValue(category, out var buffers))
            {
                buffers = ([], []);
                groups[category] = buffers;
            }

            // World units: the record counts 16 raw units to one, the same 48 per
            // three-unit cell the coordinates are stated in.
            var worldX = entity.WorldX /
                         (GbaLevelEntityTable.RawUnitsPerCell / GbaLevelArtProjection.WorldUnitsPerCell);
            var worldY = entity.WorldY /
                         (GbaLevelEntityTable.RawUnitsPerCell / GbaLevelArtProjection.WorldUnitsPerCell);
            AddMarker(buffers.Vertices, buffers.Indices, worldX, worldY, z, scale);
            placed++;
        }

        if (placed == 0)
        {
            return 0;
        }

        foreach (var (category, buffers) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var name = MeshPrefix + category.Replace(' ', '_');
            var mesh = new ModelMesh { Name = name };
            ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, name, materialIndex, buffers.Vertices, buffers.Indices);
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh, includeInScene: enabled);
        }

        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = GroupId,
            Label = $"Level entities ({placed} gaps and collectibles)",
            DefaultEnabled = false,
            IsEnabled = enabled,
            Source = ModelVisibilityGroupSource.AlternateGeometry,
            SourceReference =
                "the level record's entity table at +0x150, placed at each record's own "
                + "world X and Y and at the height this level's collision surface has there - "
                + "the engine's own rule, which computes an entity's Z from its X and Y rather "
                + "than reading a stored one. Gap names come from the cartridge's gap table; "
                + "the GRIND GAPS markers locate the level's rails but are not rail geometry."
        });

        return placed;
    }

    /// <summary>An octahedron: small, unmistakably not level geometry, and cheap.</summary>
    private static void AddMarker(
        List<ModelVertex> vertices, List<int> indices, double worldX, double worldY, double z, double scale)
    {
        var centre = new Vector3(
            (float)(worldY * scale), (float)(z * scale), (float)(worldX * scale));
        var r = (float)(MarkerRadius * scale);
        var baseIndex = vertices.Count;

        // Apex, four equator points, nadir - lifted so the marker sits ON the surface.
        Span<Vector3> points =
        [
            centre + new Vector3(0, r * 2, 0),
            centre + new Vector3(r, r, 0),
            centre + new Vector3(0, r, r),
            centre + new Vector3(-r, r, 0),
            centre + new Vector3(0, r, -r),
            centre
        ];

        foreach (var point in points)
        {
            vertices.Add(new ModelVertex(point, Vector3.UnitY, Vector4.One, Vector2.Zero));
        }

        for (var i = 0; i < 4; i++)
        {
            var a = 1 + i;
            var b = 1 + (i + 1) % 4;
            indices.AddRange([baseIndex, baseIndex + a, baseIndex + b]);
            indices.AddRange([baseIndex + 5, baseIndex + b, baseIndex + a]);
        }
    }
}

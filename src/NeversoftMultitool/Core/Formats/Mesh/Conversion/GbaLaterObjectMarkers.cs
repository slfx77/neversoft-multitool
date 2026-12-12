using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Places the level objects of THPS4, THUG, THUG2 and American Sk8land onto
///     the exported collision surface, one marker each, grouped by the record's own
///     type id.
///
///     <para>The table is <see cref="GbaLaterObjectTable" /> — a slot in the
///     collision header that the surface and rail readers both walk past. Its
///     coordinates count 48 units to a collision cell, the same as the THPS2
///     entity table, and every record of every level lands inside its own grid.</para>
///
///     <para><b>Height comes from the surface, not from the record.</b> These
///     records do carry a <c>z</c>, unlike THPS2's, but its unit does not settle:
///     measured against the ground beneath each object, the best-fitting scale is
///     not the same for all four cartridges (THUG2 is tightest at one scale,
///     Sk8land at another) and no scale puts the objects cleanly on the floor —
///     which is unsurprising, since collectibles hover and some of these sit on
///     rails or rooftops. So the marker is placed at the height this level's own
///     collision surface has at the record's X and Y, the same rule the THPS2
///     layer uses, and the stored <c>z</c> is carried in the record but not
///     applied. Claiming a height here would be a fit, not a decode.</para>
///
///     <para><b>Type ids are not named.</b> Ids 0-9 appear in every playable level
///     of all four carts, which is the right shape for the two five-letter words
///     their goal text names, but nothing in this table says which id is which
///     letter, so a marker is labelled by its raw id.</para>
///
///     <para>Default OFF: these are annotations over the level, not part of it.</para>
/// </summary>
internal static class GbaLaterObjectMarkers
{
    /// <summary>Visibility-group id for the whole marker layer.</summary>
    public const string GroupId = "gba-level-objects";

    internal const string MeshPrefix = "object__type_";

    /// <summary>The marker's half-size in world units.</summary>
    private const double MarkerRadius = 0.6;

    private const double Fixed = 4096.0;

    /// <summary>Adds the marker meshes, or nothing when this level carries no table.</summary>
    /// <returns>How many markers were placed.</returns>
    public static int Populate(
        ModelDocument document,
        ReadOnlySpan<byte> rom,
        GbaLaterCollisionSurface.Grid grid,
        double scale,
        bool enabled)
    {
        var objects = GbaLaterObjectTable.Read(rom, grid);
        if (objects.Count == 0)
            return 0;

        var unitsPerWorld = GbaLaterObjectTable.RawUnitsPerCell / GbaLevelArtProjection.WorldUnitsPerCell;
        var groups = new Dictionary<int, (List<ModelVertex> Vertices, List<int> Indices)>();
        var placed = 0;
        foreach (var placedObject in objects)
        {
            if (placedObject.IsEmpty)
                continue;
            var cellX = placedObject.CellX;
            var cellY = placedObject.CellY;
            if (cellX < 0 || cellY < 0 || cellX >= grid.Width || cellY >= grid.Height)
                continue;

            var u = placedObject.X % GbaLaterObjectTable.RawUnitsPerCell
                    * GbaThumbCpu.CellSpan / GbaLaterObjectTable.RawUnitsPerCell;
            var v = placedObject.Y % GbaLaterObjectTable.RawUnitsPerCell
                    * GbaThumbCpu.CellSpan / GbaLaterObjectTable.RawUnitsPerCell;
            double z;
            try
            {
                z = grid.HeightAt(rom, cellX, cellY, u, v) / Fixed;
            }
            catch (InvalidDataException)
            {
                // A cell whose accessor needs live gameplay state this export has
                // no scene for. The object is real; its ground is not computable.
                continue;
            }

            if (!groups.TryGetValue(placedObject.Type, out var buffers))
            {
                buffers = ([], []);
                groups[placedObject.Type] = buffers;
            }

            AddMarker(
                buffers.Vertices, buffers.Indices,
                placedObject.X / (double)unitsPerWorld, placedObject.Y / (double)unitsPerWorld, z, scale);
            placed++;
        }

        if (placed == 0)
            return 0;

        foreach (var (type, buffers) in groups.OrderBy(static group => group.Key))
        {
            var name = $"{MeshPrefix}{type:D2}";
            // A marker carries its own unlit colour rather than the level's
            // material: it has to be visible against the art it stands on, and one
            // type must read the same in every level. The colour is a deterministic
            // function of the id and means nothing on its own.
            var material = ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial
            {
                Name = name,
                BaseColor = TypeColour(type),
                DoubleSided = true,
                Unlit = true
            });
            var mesh = new ModelMesh { Name = name };
            ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, name, material, buffers.Vertices, buffers.Indices);
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh, includeInScene: enabled);
        }

        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = GroupId,
            Label = $"Level objects ({placed} across {groups.Count} types)",
            DefaultEnabled = false,
            IsEnabled = enabled,
            Source = ModelVisibilityGroupSource.AlternateGeometry,
            SourceReference =
                "the collision header's object table at +0x24, one marker per 12-byte record "
                + "{type, group, x, y, z, 0} at the record's own world X and Y and at the height "
                + "this level's collision surface has there. The record's own z is read but not "
                + "applied: its unit does not settle against the ground across the four carts. "
                + "Type ids are the record's, not names - ids 0-9 appear in every playable level "
                + "of every cart, but nothing here says which id is which collectible."
        });

        return placed;
    }

    /// <summary>A stable, evenly spaced hue per type id. Carries no meaning.</summary>
    private static Vector4 TypeColour(int type)
    {
        var hue = type * 0.61803398875 % 1.0;
        var sector = hue * 6.0;
        var f = sector - Math.Floor(sector);
        var (r, g, b) = ((int)sector % 6) switch
        {
            0 => (1.0, f, 0.0),
            1 => (1.0 - f, 1.0, 0.0),
            2 => (0.0, 1.0, f),
            3 => (0.0, 1.0 - f, 1.0),
            4 => (f, 0.0, 1.0),
            _ => (1.0, 0.0, 1.0 - f)
        };
        return new Vector4((float)r, (float)g, (float)b, 1f);
    }

    /// <summary>An octahedron: small, unmistakably not level geometry, and cheap.</summary>
    private static void AddMarker(
        List<ModelVertex> vertices, List<int> indices, double worldX, double worldY, double z, double scale)
    {
        var centre = new Vector3(
            (float)(worldY * scale), (float)(z * scale), (float)(worldX * scale));
        var r = (float)(MarkerRadius * scale);
        var baseIndex = vertices.Count;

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
            vertices.Add(new ModelVertex(point, Vector3.UnitY, new Vector4(1f, 1f, 1f, 1f), Vector2.Zero));

        ReadOnlySpan<int> faces =
        [
            0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 1,
            5, 2, 1, 5, 3, 2, 5, 4, 3, 5, 1, 4
        ];
        foreach (var index in faces)
            indices.Add(baseIndex + index);
    }
}

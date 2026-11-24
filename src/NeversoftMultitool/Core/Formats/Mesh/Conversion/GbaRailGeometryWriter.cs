using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Draws a THPS2 level's rails onto its exported collision surface: the
///     grindable lines the engine itself simulates, each one a thin bar along
///     the cartridge's stated placement at the cartridge's stated height.
///     <para>
///         <b>Nothing here is fitted.</b> A rail is a placement of a profile
///         inside a cell, read from the rail tables by <see cref="GbaRailTable" />
///         exactly as the rail handler at <c>0x0800AB84</c> reads them; the line's
///         position is the profile's cross coordinate in the cell's shape space, put
///         back on the cell through the inverse of the same D4 transform the height
///         query uses, and its height is the profile's cubic evaluated in the
///         engine's integer arithmetic. The bar is a viewer convention — common GLB
///         viewers ignore line primitives — so a rail is widened to a thin square
///         section, the same reason Downhill Jam's polylines ship as ribbons.
///     </para>
///     <para>
///         Default ON: unlike the entity markers this is level geometry the
///         game plays, and the user asked for it.
///     </para>
/// </summary>
internal static class GbaRailGeometryWriter
{
    /// <summary>Visibility-group id for the rail layer.</summary>
    public const string GroupId = "gba-rails";

    /// <summary>Mesh-name prefix a reader can key on.</summary>
    public const string MeshPrefix = "rails__";

    /// <summary>Half the bar's section, in world units — a handrail's few centimetres.</summary>
    private const double RailRadius = 0.08;

    /// <summary>Straight pieces per cell: enough for the one curved profile.</summary>
    private const int PiecesPerCell = 4;

    private const double Fixed = 4096.0;

    /// <summary>Adds the rail bars, or does nothing when the level has none.</summary>
    /// <returns>How many straight pieces were drawn.</returns>
    public static int Populate(
        ModelDocument document,
        ReadOnlySpan<byte> rom,
        GbaCollisionSurface.Grid grid,
        int materialIndex,
        double scale,
        bool enabled)
    {
        var table = GbaRailTable.Read(rom);
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var pieces = 0;
        var cells = 0;

        for (var gy = 0; gy < grid.Height; gy++)
        {
            for (var gx = 0; gx < grid.Width; gx++)
            {
                var placements = GbaRailTable.PlacementsInCell(rom, table, grid, gx, gy);
                if (placements.Count == 0)
                {
                    continue;
                }

                cells++;

                var shape = grid.CellAt(gx, gy).Shape;
                foreach (var placement in placements)
                {
                    pieces += AddPlacement(vertices, indices, placement, shape, gx, gy, scale);
                }
            }
        }

        if (pieces == 0)
        {
            return 0;
        }

        var name = MeshPrefix + "grind";
        var mesh = new ModelMesh { Name = name };
        ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, vertices, indices);
        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh, includeInScene: enabled);

        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = GroupId,
            Label = $"Rails ({cells} cells)",
            DefaultEnabled = true,
            IsEnabled = enabled,
            Source = ModelVisibilityGroupSource.AlternateGeometry,
            SourceReference =
                "the cartridge's rail tables at 0x0874E024, read the way the rail handler at "
                + "0x0800AB84 reads them: a grindable material's cell names a set of axis-aligned "
                + "placements, each a profile with a cross position, a parameter range and a cubic "
                + "height. The bars are those lines widened for viewers that ignore line primitives."
        });

        return pieces;
    }

    /// <summary>One placement's bars inside its cell; returns how many were drawn.</summary>
    private static int AddPlacement(
        List<ModelVertex> vertices, List<int> indices, GbaRailTable.Placement placement,
        int shape, int gx, int gy, double scale)
    {
        var (t0, t1) = placement.ParameterRange()!.Value;
        var points = new Vector3[PiecesPerCell + 1];
        for (var i = 0; i <= PiecesPerCell; i++)
        {
            var t = t0 + (int)((long)(t1 - t0) * i / PiecesPerCell);
            var (a, b, height) = placement.PointAt(t);
            var (u, v) = GbaCollisionSurface.InverseShapeTransform(shape, a, b);
            points[i] = ToGlb(
                gx * GbaLevelArtProjection.WorldUnitsPerCell + u / Fixed,
                gy * GbaLevelArtProjection.WorldUnitsPerCell + v / Fixed,
                height / Fixed,
                scale);
        }

        var pieces = 0;
        for (var i = 0; i < PiecesPerCell; i++)
        {
            if (points[i] == points[i + 1])
            {
                continue;
            }

            AddBar(vertices, indices, points[i], points[i + 1], (float)(RailRadius * scale));
            pieces++;
        }

        return pieces;
    }

    // The same convention as the entity markers and the surface: GLB x is world
    // Y, GLB y is height, GLB z is world X.
    private static Vector3 ToGlb(double worldX, double worldY, double z, double scale)
    {
        return new Vector3((float)(worldY * scale), (float)(z * scale), (float)(worldX * scale));
    }

    /// <summary>A square-section bar from <paramref name="p0" /> to <paramref name="p1" />.</summary>
    internal static void AddBar(List<ModelVertex> vertices, List<int> indices, Vector3 p0, Vector3 p1, float radius)
    {
        var axis = Vector3.Normalize(p1 - p0);
        var reference = MathF.Abs(Vector3.Dot(axis, Vector3.UnitY)) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
        var side = Vector3.Normalize(Vector3.Cross(axis, reference)) * radius;
        var up = Vector3.Normalize(Vector3.Cross(side, axis)) * radius;

        Span<Vector3> corners =
        [
            p0 - side - up, p0 + side - up, p0 + side + up, p0 - side + up,
            p1 - side - up, p1 + side - up, p1 + side + up, p1 - side + up
        ];

        // Six faces, each two triangles, wound outward.
        ReadOnlySpan<int> faces =
        [
            0, 1, 2, 3, // start cap (faces -axis)
            5, 4, 7, 6, // end cap (faces +axis)
            0, 4, 5, 1, // -up
            3, 2, 6, 7, // +up
            0, 3, 7, 4, // -side
            1, 5, 6, 2 // +side
        ];
        for (var f = 0; f < faces.Length; f += 4)
        {
            var a = corners[faces[f]];
            var b = corners[faces[f + 1]];
            var c = corners[faces[f + 2]];
            var d = corners[faces[f + 3]];
            var normal = Vector3.Cross(b - a, c - a);
            normal = normal.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(normal);
            // Flip caps and sides so every normal points away from the bar.
            var centre = (p0 + p1) * 0.5f;
            if (Vector3.Dot(normal, (a + b + c + d) * 0.25f - centre) < 0)
            {
                (b, d) = (d, b);
                normal = -normal;
            }

            ModelDocumentGeometryAdapter.AddTriangle(vertices, indices,
                new ModelVertex(a, normal, Vector4.One, Vector2.Zero),
                new ModelVertex(b, normal, Vector4.One, Vector2.Zero),
                new ModelVertex(c, normal, Vector4.One, Vector2.Zero));
            ModelDocumentGeometryAdapter.AddTriangle(vertices, indices,
                new ModelVertex(a, normal, Vector4.One, Vector2.Zero),
                new ModelVertex(c, normal, Vector4.One, Vector2.Zero),
                new ModelVertex(d, normal, Vector4.One, Vector2.Zero));
        }
    }
}

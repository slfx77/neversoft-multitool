using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Draws a THPS3-through-Sk8land level's rails onto its exported collision
///     surface: every rail record the level's cells list, as thin bars along the
///     line, arc or ground-following path its own handler pair defines
///     (<see cref="GbaLaterRailNetwork" />).
///     <para>
///         <b>Nothing here is fitted.</b> A line is its two stored endpoints; an
///         arc is the quarter ellipse from <c>P0</c> to <c>P1</c> about the stored
///         corner, which is what the arc handler snaps to; a ground line takes its
///         height from the collision surface the way the handler calls the height
///         query; a point rail is a post at <c>C</c>. Rails whose presence the engine
///         gates on runtime state (a non-zero enable index, or the gated pair) go
///         behind a second, default-off group, the way the PSX ghost layer does.
///     </para>
/// </summary>
internal static class GbaLaterRailGeometryWriter
{
    /// <summary>The same group id THPS2's rails use, so one toggle serves every cart.</summary>
    public const string GroupId = GbaRailGeometryWriter.GroupId;

    /// <summary>Rails whose presence depends on runtime state.</summary>
    public const string ConditionalGroupId = "gba-rails-conditional";

    private const double RailRadius = 0.08;
    private const int ArcPieces = 8;
    private const int GroundPieces = 6;
    private const int GroundSamples = 5;
    private const int PostHeight = 0x800;
    private const double Fixed = 4096.0;

    public static Result Populate(
        ModelDocument document,
        ReadOnlySpan<byte> rom,
        GbaLaterRailNetwork.Network network,
        IGbaCollisionGrid grid,
        int materialIndex,
        double scale,
        bool enabled,
        bool conditionalEnabled)
    {
        var main = (Vertices: new List<ModelVertex>(), Indices: new List<int>());
        var conditional = (Vertices: new List<ModelVertex>(), Indices: new List<int>());
        var drawn = 0;
        var drawnConditional = 0;
        var approximated = 0;
        var skipped = 0;
        var radius = (float)(RailRadius * scale);

        foreach (var rail in network.Rails)
        {
            var points = PathOf(rail, rom, grid, out var approximate);
            if (points == null)
            {
                skipped++;
                continue;
            }

            if (approximate)
            {
                approximated++;
            }

            var target = rail.IsConditional ? conditional : main;
            for (var i = 0; i + 1 < points.Count; i++)
            {
                var a = ToGlb(points[i], scale);
                var b = ToGlb(points[i + 1], scale);
                if (a != b)
                {
                    GbaRailGeometryWriter.AddBar(target.Vertices, target.Indices, a, b, radius);
                }
            }

            if (rail.IsConditional)
            {
                drawnConditional++;
            }
            else
            {
                drawn++;
            }
        }

        // Registered maps publish selected layers as scene roots. Older compatibility exports
        // of approximately registered maps retain all rail groups alongside the level artwork.
        var registered = document.NativeSource is GbaLevelNativeSource { StoredArtOrigin: not null };
        if (registered && (drawn > 0 || drawnConditional > 0))
        {
            materialIndex = ModelDocumentGeometryAdapter.AddMaterial(document, new RenderMaterial { Name = "Level overlays" });
        }

        if (drawn > 0)
        {
            Emit(document, GbaRailGeometryWriter.MeshPrefix + "grind", materialIndex, main, enabled || !registered);
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = GroupId,
                Label = $"Rails ({drawn})",
                DefaultEnabled = true,
                IsEnabled = enabled,
                Source = ModelVisibilityGroupSource.AlternateGeometry,
                SourceReference =
                    "the level's rail records, reached from each cell's rail-list index through the "
                    + "node pool the collision header (or THPS3's level record) names, each drawn along "
                    + "the path its own snap handler defines: a line between its endpoints, a quarter "
                    + "ellipse about its corner, or a ground-following line. Bars widen the lines for "
                    + "viewers that ignore line primitives."
            });
        }

        if (drawnConditional > 0)
        {
            Emit(document, GbaRailGeometryWriter.MeshPrefix + "conditional", materialIndex, conditional, conditionalEnabled || !registered);
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = ConditionalGroupId,
                Label = $"Conditional rails ({drawnConditional})",
                DefaultEnabled = false,
                IsEnabled = conditionalEnabled,
                Source = ModelVisibilityGroupSource.TriggerCondition,
                SourceReference =
                    "rail records whose enable index (flags >> 8) is non-zero, or whose handler is "
                    + "the gated line: the walker consults a runtime enable table before offering "
                    + "them, so whether they exist depends on the level's objects and goals."
            });
        }

        return new Result(drawn, drawnConditional, approximated, skipped);
    }

    private static void Emit(
        ModelDocument document, string name, int materialIndex, (List<ModelVertex> Vertices, List<int> Indices) buffers,
        bool includeInScene)
    {
        var mesh = new ModelMesh { Name = name };
        ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, buffers.Vertices, buffers.Indices);
        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh, includeInScene: includeInScene);
    }

    /// <summary>The rail's path in 20.12 world units, or null when its kind is unknown.</summary>
    internal static List<GbaLaterRailNetwork.Point3>? PathOf(
        GbaLaterRailNetwork.Rail rail, ReadOnlySpan<byte> rom, IGbaCollisionGrid grid, out bool approximate)
    {
        approximate = false;
        switch (rail.Kind)
        {
            case GbaLaterRailNetwork.RailKind.Line:
            case GbaLaterRailNetwork.RailKind.GatedLine:
                return [rail.P0, rail.P1];

            case GbaLaterRailNetwork.RailKind.Arc:
            case GbaLaterRailNetwork.RailKind.ArcVariant:
                if (rail.HasCornerCentre)
                {
                    return ArcPath(rail);
                }
                // A record the arc handler owns whose centre is not a corner: the
                // chord is the honest fallback, and it is counted.
                approximate = true;
                return [rail.P0, rail.P1];

            case GbaLaterRailNetwork.RailKind.GroundLine:
                return GroundPath(rail, rom, grid);

            case GbaLaterRailNetwork.RailKind.Point:
                return [rail.C, rail.C with { Z = rail.C.Z + PostHeight }];

            default:
                return null;
        }
    }

    // The quarter ellipse the arc handler snaps to: from P0 at angle 0 to P1 at
    // angle pi/2 about the corner C, height linear in the angle.
    private static List<GbaLaterRailNetwork.Point3> ArcPath(GbaLaterRailNetwork.Rail rail)
    {
        var (p0, p1, c) = (rail.P0, rail.P1, rail.C);
        var cornerAtP1X = c.X == p1.X && c.Y == p0.Y;
        var points = new List<GbaLaterRailNetwork.Point3>(ArcPieces + 1);
        for (var i = 0; i <= ArcPieces; i++)
        {
            var theta = Math.PI / 2 * i / ArcPieces;
            double x, y;
            if (cornerAtP1X)
            {
                x = c.X + (p0.X - c.X) * Math.Cos(theta);
                y = c.Y + (p1.Y - c.Y) * Math.Sin(theta);
            }
            else
            {
                x = c.X + (p1.X - c.X) * Math.Sin(theta);
                y = c.Y + (p0.Y - c.Y) * Math.Cos(theta);
            }

            var z = p0.Z + (p1.Z - p0.Z) * (double)i / ArcPieces;
            points.Add(new GbaLaterRailNetwork.Point3((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(z)));
        }

        return points;
    }

    // The ground line: its xy is the stored segment, its height the collision
    // surface's at each sample - the handler calls the height query for that.
    private static List<GbaLaterRailNetwork.Point3> GroundPath(
        GbaLaterRailNetwork.Rail rail, ReadOnlySpan<byte> rom, IGbaCollisionGrid grid)
    {
        var points = new List<GbaLaterRailNetwork.Point3>(GroundPieces + 1);
        for (var i = 0; i <= GroundPieces; i++)
        {
            var t = (double)i / GroundPieces;
            var x = (int)Math.Round(rail.P0.X + (rail.P1.X - rail.P0.X) * t);
            var y = (int)Math.Round(rail.P0.Y + (rail.P1.Y - rail.P0.Y) * t);
            var z = (int)Math.Round(rail.P0.Z + (rail.P1.Z - rail.P0.Z) * t);
            var cx = Math.DivRem(x, GbaLaterRailNetwork.CellSpan, out var u);
            var cy = Math.DivRem(y, GbaLaterRailNetwork.CellSpan, out var v);
            if (cx >= 0 && cy >= 0 && cx < grid.Width && cy < grid.Height && u >= 0 && v >= 0)
            {
                var samples = grid.SampleCell(rom, cx, cy, GroundSamples);
                var si = Math.Min(GroundSamples - 1, u * GroundSamples / GbaLaterRailNetwork.CellSpan);
                var sj = Math.Min(GroundSamples - 1, v * GroundSamples / GbaLaterRailNetwork.CellSpan);
                z = samples[sj * GroundSamples + si];
            }

            points.Add(new GbaLaterRailNetwork.Point3(x, y, z));
        }

        return points;
    }

    // The same convention as the surface: GLB x is world Y, y is height, z is world X.
    private static Vector3 ToGlb(GbaLaterRailNetwork.Point3 p, double scale)
    {
        return new Vector3((float)(p.Y / Fixed * scale), (float)(p.Z / Fixed * scale), (float)(p.X / Fixed * scale));
    }

    /// <summary>What was drawn.</summary>
    public readonly record struct Result(int Rails, int Conditional, int Approximated, int Skipped);
}

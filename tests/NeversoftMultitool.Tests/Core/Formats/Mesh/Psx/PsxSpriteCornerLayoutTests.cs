// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the sprite corner layout of synthetic meshes: the layout of Spider-Man final l3a1a_o mesh 4 first, then
///     each arrangement whose expansion is not established, which must be refused with a reason naming the vertex.
/// </summary>
public sealed class PsxSpriteCornerLayoutTests
{
    private const ushort CornerType = 0x0010;
    private const float ScaleDivisor = 2.25f;

    /// <summary>
    ///     l3a1a_o mesh 4: two coincident positions at each end of the axis, then four corners. The far pair names the
    ///     axis reversed (anchor 2 and 3, mate 0), as the authored data does.
    /// </summary>
    [Fact]
    public void ReadsTheSuffixRunOfCorners()
    {
        Assert.True(PsxSpriteCornerLayout.TryRead(L3a1aOMesh4(), out var layout, out var reason), reason);

        Assert.Equal(string.Empty, reason);
        Assert.Equal(4, layout.FirstCornerIndex);
        Assert.Equal([4, 5, 6, 7], layout.Corners.Select(static corner => corner.VertexIndex));
        Assert.Equal([0, 1, 2, 3], layout.Corners.Select(static corner => corner.AnchorIndex));
        Assert.Equal([2, 2, 0, 0], layout.Corners.Select(static corner => corner.MateIndex));
        Assert.Equal([(short)900, (short)-898, (short)-898, (short)900],
            layout.Corners.Select(static corner => corner.HalfWidth));
    }

    /// <summary>A vertex index finds its corner; a position or an index past the mesh finds none.</summary>
    [Fact]
    public void FindsTheCornerOfAVertex()
    {
        Assert.True(PsxSpriteCornerLayout.TryRead(L3a1aOMesh4(), out var layout, out _));

        Assert.True(layout.TryGetCorner(5, out var corner));
        Assert.Equal(new PsxSpriteCorner(5, 1, 2, -898), corner);
        Assert.False(layout.TryGetCorner(3, out _));
        Assert.False(layout.TryGetCorner(8, out _));
        Assert.False(layout.TryGetCorner(uint.MaxValue, out _));
    }

    /// <summary>
    ///     Each arrangement the game's handler would expand without an established result, and each vertex type
    ///     other than 0 and 0x10, is refused with a reason naming the vertex.
    /// </summary>
    /// <param name="change">The change made to l3a1a_o mesh 4.</param>
    /// <param name="expected">Text the reason must contain.</param>
    [Theory]
    [InlineData("type 0 after a corner", "Vertex 5 is a type 0 position after the first sprite corner, vertex 4")]
    [InlineData("raw X 12", "anchor offset 12 and mate offset 16")]
    [InlineData("raw X 32", "names anchor 4 and mate 2; both must be positions before the first corner, vertex 4")]
    [InlineData("anchor equals mate", "names vertex 2 as both anchor and mate")]
    [InlineData("coincident anchor and mate", "has its anchor 0 and mate 1 at the same stored position")]
    [InlineData("type 0x12", "Vertex 4 has type 0x0012")]
    [InlineData("type 1", "Vertex 0 has type 0x0001")]
    [InlineData("type 2", "Vertex 0 has type 0x0002")]
    [InlineData("no corners", "The mesh has no sprite corners.")]
    public void RefusesAnArrangementWhoseExpansionIsNotEstablished(string change, string expected)
    {
        var vertices = L3a1aOMesh4().Vertices;
        switch (change)
        {
            case "type 0 after a corner":
                vertices[5] = Position(0, 0, 0);
                break;
            case "raw X 12":
                vertices[4] = Vertex(12, 16, 900, CornerType);
                break;
            case "raw X 32":
                vertices[4] = Corner(4, 2, 900);
                break;
            case "anchor equals mate":
                vertices[4] = Corner(2, 2, 900);
                break;
            case "coincident anchor and mate":
                vertices[4] = Corner(0, 1, 900);
                break;
            case "type 0x12":
                vertices[4] = Vertex(0, 16, 900, 0x0012);
                break;
            case "type 1":
                vertices[0] = Vertex(0, 529, 0, 0x0001);
                break;
            case "type 2":
                vertices[0] = Vertex(0, 529, 0, 0x0002);
                break;
            default:
                vertices.RemoveRange(4, 4);
                break;
        }

        var mesh = new PsxMesh { Vertices = vertices, Normals = [], Faces = [] };

        Assert.False(PsxSpriteCornerLayout.TryRead(mesh, out var layout, out var reason));
        Assert.Null(layout);
        Assert.Contains(expected, reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Spider-Man final l3a1a_o mesh 4 as stored: positions (0,529,0) twice and (0,-528,0) twice, then corners
    ///     naming anchors 0 to 3 and mates 2, 2, 0, 0 with half-widths 900, -898, -898 and 900.
    /// </summary>
    /// <returns>The mesh, with no faces.</returns>
    internal static PsxMesh L3a1aOMesh4() => new()
    {
        Vertices =
        [
            Position(0, 529, 0), Position(0, 529, 0), Position(0, -528, 0), Position(0, -528, 0),
            Corner(0, 2, 900), Corner(1, 2, -898), Corner(2, 0, -898), Corner(3, 0, 900)
        ],
        Normals = [],
        Faces = []
    };

    private static PsxVertex Position(short x, short y, short z) => Vertex(x, y, z, 0);

    private static PsxVertex Corner(int anchor, int mate, short halfWidth) =>
        Vertex((short)(anchor * 8), (short)(mate * 8), halfWidth, CornerType);

    /// <summary>A vertex as the geometry reader builds it: the raw fields and the same values in model units.</summary>
    private static PsxVertex Vertex(short x, short y, short z, ushort type) => new()
    {
        X = x / ScaleDivisor,
        Y = y / ScaleDivisor,
        Z = z / ScaleDivisor,
        Type = type,
        RawX = x,
        RawY = y,
        RawZ = z
    };
}

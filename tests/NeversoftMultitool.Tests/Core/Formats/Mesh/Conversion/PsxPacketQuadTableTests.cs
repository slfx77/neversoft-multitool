// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxPacketQuadTableTests
{
    [Fact]
    public void RolesFollowTheTrianglesTheWriterKeeps()
    {
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var roles = new List<byte>();
        // A triangle, a whole quad, a quad whose first half (v0, v2, v1) is degenerate, and a degenerate triangle.
        Emit(false, new(0, 0, 0), new(1, 0, 0), new(0, 1, 0));
        Emit(true, new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0));
        Emit(true, new(0, 0, 0), new(0, 0, 0), new(0, 1, 0), new(1, 1, 0));
        Emit(false, new(0, 0, 0), new(0, 0, 0), new(0, 1, 0));
        var mesh = new ModelMesh { Name = "mesh" };
        var primitive = ModelDocumentGeometryAdapter.AddPrimitive(mesh, "mat_000", 0, vertices, indices);
        var table = new PsxPacketQuadTable();
        table.Attach(primitive, roles);

        Assert.NotNull(primitive);
        Assert.Equal(4, primitive.TriangleCount);
        Assert.Equal(new[]
        {
            PsxPacketQuadTable.Triangle, PsxPacketQuadTable.QuadFirst, PsxPacketQuadTable.QuadSecond,
            PsxPacketQuadTable.QuadAlone
        }, table.Find(primitive));

        void Emit(bool quad, Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3 = default)
        {
            var before = indices.Count;
            ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, Corner(v0), Corner(v2), Corner(v1));
            if (quad)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, Corner(v1), Corner(v2), Corner(v3));
            }

            PsxPacketQuadTable.Record(roles, quad, (indices.Count - before) / 3);
        }
    }

    [Fact]
    public void APrimitiveTheRolesDoNotCoverGetsNoEntry()
    {
        var table = new PsxPacketQuadTable();
        var two = Primitive(2);
        table.Attach(two, [PsxPacketQuadTable.Triangle]);
        Assert.Null(table.Find(two));

        // A triangle that added two triangles is not explained.
        var roles = new List<byte>();
        PsxPacketQuadTable.Record(roles, false, 2);
        table.Attach(two, roles);
        Assert.Null(table.Find(two));

        table.Attach(null, [PsxPacketQuadTable.Triangle]);
        table.Attach(two, [PsxPacketQuadTable.QuadFirst, PsxPacketQuadTable.QuadSecond]);
        Assert.Equal(new[] { PsxPacketQuadTable.QuadFirst, PsxPacketQuadTable.QuadSecond }, table.Find(two));
        Assert.Null(table.Find(Primitive(2)));
    }

    private static ModelVertex Corner(Vector3 position) => new(position, Vector3.UnitZ, Vector4.One, Vector2.Zero);

    private static ModelPrimitive Primitive(int triangles) => new()
    {
        Name = "mat_000",
        Vertices = new ModelVertex[triangles * 3],
        Indices = Enumerable.Range(0, triangles * 3).ToArray()
    };
}

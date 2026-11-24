using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class RwBspGlbTexCoordTests
{
    [Fact]
    public void DirectExportKeepsAnOriginalUv1SeamAtAnOtherwiseIdenticalVertex()
    {
        var color = new Vector4(0.005f, 0.011f, 0.015f, 1f);
        var origin = new ModelVertex(Vector3.Zero, Vector3.UnitZ, color, new Vector2(0.25f, 0.5f));
        var primitive = new ModelPrimitive
        {
            Name = "lightmap seam",
            Vertices = [
                origin, origin with { Position = Vector3.UnitX }, origin with { Position = Vector3.UnitY },
                origin, origin with { Position = new Vector3(1, 1, 0) }
            ],
            Indices = [0, 1, 2, 3, 4, 2],
            SecondaryTexCoords = [new(1.125f, -0.25f), Vector2.UnitX, Vector2.UnitY, new(-0.5f, 2f), Vector2.One]
        };
        var directory = Directory.CreateTempSubdirectory("nmt-bsp-uv-");
        try
        {
            var result = ModelExportService.Export(Document(primitive), new MeshExportRequest
            {
                OutputDirectory = directory.FullName,
                CancellationToken = TestContext.Current.CancellationToken
            });
            Assert.Equal(2, result.Triangles);
            var model = ModelRoot.Load(Assert.Single(result.OutputPaths));
            var written = Assert.Single(Assert.Single(model.LogicalMeshes).Primitives);
            var positions = written.GetVertexAccessor("POSITION").AsVector3Array();
            var primary = written.GetVertexAccessor("TEXCOORD_0").AsVector2Array();
            var secondary = written.GetVertexAccessor("TEXCOORD_1");
            Assert.Equal(EncodingType.FLOAT, secondary.Encoding);
            var actual = secondary.AsVector2Array();
            var seam = written.GetIndices().Select(i => (int)i).Distinct().Where(i => positions[i] == Vector3.Zero).ToArray();
            Assert.Equal(2, seam.Length);
            Assert.All(seam, i => Assert.Equal(origin.TexCoord, primary[i]));
            Assert.Equal(new[] { new Vector2(-0.5f, 2f), new Vector2(1.125f, -0.25f) },
                seam.Select(i => actual[i]).OrderBy(uv => uv.X).ToArray());
            var colors = written.GetVertexAccessor("COLOR_0");
            Assert.Equal(EncodingType.UNSIGNED_SHORT, colors.Encoding);
            Assert.True(colors.Normalized);
            Assert.InRange(MathF.Abs(colors.AsVector4Array()[seam[0]].X - color.X), 0f, 1f / 65535);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void MixedBatchesOnlyWriteUv1ForCornersWithAnAuthoredSecondSet()
    {
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
            .Select(v => new ModelVertex(v, Vector3.UnitZ, Vector4.One, Vector2.Zero)).ToArray();
        var plain = new ModelPrimitive { Name = "ordinary", Vertices = vertices, Indices = [0, 1, 2] };
        var dual = new ModelPrimitive
        {
            Name = "second UV", Vertices = vertices, Indices = [0, 1, 2],
            SecondaryTexCoords = [Vector2.One, Vector2.UnitX, Vector2.UnitY]
        };
        var (bytes, triangles) = ModelExportService.BuildGlbBytes(Document(plain, dual));
        Assert.Equal(2, triangles);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes);
        var primitives = ModelRoot.ReadGLB(stream).LogicalMeshes.SelectMany(m => m.Primitives).ToArray();
        Assert.Equal(2, primitives.Length);
        Assert.Single(primitives, p => p.GetVertexAccessor("TEXCOORD_1") is not null);
        Assert.Single(primitives, p => p.GetVertexAccessor("TEXCOORD_1") is null);
    }

    [Fact]
    public void OrderedBspClipsOnlyNonfiniteSecondaryUvsAndRetainsDrawWindingInGlb()
    {
        var sector = new RwBspSection
        {
            MatListWindowBase = 0,
            Vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One],
            Normals = null, Colors = null, UVs = null,
            SecondaryUVs = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, new(float.NaN, 1f)],
            Triangles = [new(0, 1, 2, 0), new(0, 3, 2, 0), new(0, 1, 2, 0)]
        };
        var source = new RwBinMeshBatch(0, [0, 2, 1, 0, 3, 2, 0, 1, 2]);
        var batch = new RwBspDrawBatch(0, 0, sector, source, new[] { 0, 2, 1, 3, 4, 5, 6, 7, 8 });
        var document = Document();
        var writer = new RwBspPrimitiveWriter(document.Meshes[0], 0, 0);
        writer.AddBatch(batch, TestContext.Current.CancellationToken);
        writer.Flush();
        Assert.True(float.IsNaN(sector.SecondaryUVs[3].X));

        var (bytes, triangles) = ModelExportService.BuildGlbBytes(document);
        Assert.Equal(3, triangles);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes);
        var written = ModelRoot.ReadGLB(stream).LogicalMeshes.SelectMany(m => m.Primitives).ToArray();
        Assert.Equal(new[] { true, false, true }, written.Select(p => p.GetVertexAccessor("TEXCOORD_1") is not null));
        var corners = written.SelectMany(p =>
        {
            var positions = p.GetVertexAccessor("POSITION").AsVector3Array();
            return p.GetIndices().Select(i => positions[(int)i]);
        });
        Assert.Equal(source.Indices.Select(i => sector.Vertices[i]), corners);
    }

    private static ModelDocument Document(params ModelPrimitive[] primitives)
    {
        var document = new ModelDocument { Name = "level", SourceKind = ModelSourceKind.RenderWareBsp };
        var mesh = new ModelMesh { Name = "level" };
        mesh.Primitives.AddRange(primitives);
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = mesh.Name, MeshIndex = 0 });
        return document;
    }
}

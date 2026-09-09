using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GltfAuthoredNormalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BothGlbPaths_PreserveAuthoredNormalsOnlyWhenRequested(bool preserve, bool disk)
    {
        var document = new ModelDocument { Name = "authored", PreserveVertexNormals = preserve };
        document.Materials.Add(new RenderMaterial { Name = "material" });
        var mesh = new ModelMesh { Name = "two_faces" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "two_faces",
            MaterialIndex = 0,
            Vertices =
            [
                Vertex(Vector3.Zero, Vector3.UnitZ), Vertex(Vector3.UnitX, Vector3.UnitZ),
                Vertex(Vector3.UnitY, Vector3.UnitZ), Vertex(Vector3.Zero, Vector3.UnitX),
                Vertex(Vector3.UnitY, Vector3.UnitX), Vertex(Vector3.UnitZ, Vector3.UnitX)
            ],
            Indices = [0, 1, 2, 3, 4, 5]
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
        var output = Path.Combine(Path.GetTempPath(), "NsmAuthoredNormals_" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] bytes;
            var exporter = new GltfModelExporter();
            if (disk)
            {
                var result = exporter.Export(document, new MeshExportRequest { OutputDirectory = output });
                Assert.Equal(2, result.Triangles);
                bytes = File.ReadAllBytes(Assert.Single(result.OutputPaths));
            }
            else
            {
                var result = exporter.BuildGlbBytes(document);
                Assert.Equal(2, result.Triangles);
                bytes = Assert.IsType<byte[]>(result.GlbBytes);
            }

            using var stream = new MemoryStream(bytes);
            var glb = ModelRoot.ReadGLB(stream);
            var primitive = Assert.Single(Assert.Single(glb.LogicalMeshes).Primitives);
            var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
            var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
            var originNormals = Enumerable.Range(0, positions.Count).Where(i => positions[i] == Vector3.Zero)
                .Select(i => normals[i]).ToArray();
            Assert.Equal(2, originNormals.Length);
            if (preserve)
            {
                Assert.Contains(originNormals, normal => Vector3.Distance(normal, Vector3.UnitX) < 1e-6);
                Assert.Contains(originNormals, normal => Vector3.Distance(normal, Vector3.UnitZ) < 1e-6);
            }
            else
            {
                var smooth = Vector3.Normalize(Vector3.UnitX + Vector3.UnitZ);
                Assert.All(originNormals, normal => Assert.True(Vector3.Distance(normal, smooth) < 1e-6));
            }
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    private static ModelVertex Vertex(Vector3 position, Vector3 normal)
    {
        return new ModelVertex(position, normal, Vector4.One, Vector2.Zero);
    }
}
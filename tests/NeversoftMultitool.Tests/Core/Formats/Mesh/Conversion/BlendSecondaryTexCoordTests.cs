using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendSecondaryTexCoordTests
{
    [Fact]
    public void WritesOriginalSecondaryCoordinatesOnlyForPrimitivesThatDeclareThem()
    {
        Vector2[] coords = [new(-0.25f, 2.5f), new(1.5f, -1), new(0, 0.75f)];
        var document = Document(coords, null);
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "coordinates.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var primitives = manifest.RootElement.GetProperty("Meshes")[0].GetProperty("Primitives");
        Assert.False(primitives[1].TryGetProperty("SecondaryTexCoordBuffer", out _));
        var path = primitives[0].GetProperty("SecondaryTexCoordBuffer").GetString()!;
        Assert.Equal(path, Assert.Single(archive.Entries, entry => entry.FullName.EndsWith(".uv1.bin", StringComparison.Ordinal)).FullName);
        using var reader = new BinaryReader(archive.GetEntry(path)!.Open());
        foreach (var expected in coords)
            Assert.Equal(expected, new Vector2(reader.ReadSingle(), reader.ReadSingle()));
        Assert.Equal(-1, reader.BaseStream.ReadByte());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void RejectsMismatchedSecondaryCoordinatesBeforeWriting(int count)
    {
        using var output = new MemoryStream();
        var document = Document(new Vector2[count]);
        Assert.Throws<InvalidDataException>(() => BlendPackageWriter.Write(document, output, "invalid.blend"));
        Assert.Equal(0, output.Length);
    }

    private static ModelDocument Document(params Vector2[]?[] coordinates)
    {
        var document = new ModelDocument { Name = "UV fixture" };
        var mesh = new ModelMesh { Name = "mesh" };
        foreach (var uv in coordinates)
        {
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = "triangle",
                Vertices = [new(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                    new(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                    new(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)],
                Indices = [2, 0, 1],
                SecondaryTexCoords = uv
            });
        }
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 0 });
        return document;
    }
}

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ThawSceneMeshVertexStrideTests
{
    [Fact]
    public void ReadSMesh_NegativeFaceCount_ThrowsInvalidData()
    {
        var data = new byte[224];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), -1);
        using var reader = new BinaryReader(new MemoryStream(data, false));

        var exception = Assert.Throws<InvalidDataException>(() => ThawSceneMeshSupport.ReadSMesh(reader, 0, 0, 0, []));

        Assert.Equal("THAW mesh face count -1 is invalid", exception.Message);
    }

    [Fact]
    public void ReadSMesh_VertexStrideShorterThanDecodedFields_SkipsVertices()
    {
        using var reader = CreateMeshReader(19);

        var mesh = ThawSceneMeshSupport.ReadSMesh(reader, 0, 0, 0, []);

        Assert.Empty(mesh.Vertices);
    }

    [Fact]
    public void ReadSMesh_ExactVertexStride_DecodesVertex()
    {
        using var reader = CreateMeshReader(20);

        var mesh = ThawSceneMeshSupport.ReadSMesh(reader, 0, 0, 0, []);

        Assert.Single(mesh.Vertices);
    }

    [Fact]
    public void ReadSMesh_ChromeWithoutCoordinates_IsLaidOutByItsNormals()
    {
        using var reader = CreateMeshReader(24);
        reader.BaseStream.Position = 0;
        const int hasNormals = 4;
        var chrome = new XbxMaterial { Passes = [new XbxPass { Flags = XbxMaterialFlags.Environment }], NumPasses = 1 };

        var mesh = ThawSceneMeshSupport.ReadSMesh(reader, 0, 0, hasNormals, [chrome]);

        // A normal of zero length looks at the middle of the picture.
        Assert.Equal(new System.Numerics.Vector2(.5f), Assert.Single(mesh.Vertices).TexCoord);
    }

    private static BinaryReader CreateMeshReader(byte vertexStride)
    {
        const int headerSize = 224;
        const int decodedVertexSize = 24;
        var data = new byte[headerSize + decodedVertexSize];
        data[24] = vertexStride;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(38), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(124), headerSize);
        return new BinaryReader(new MemoryStream(data, false));
    }
}
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Scene;

public sealed class Ps2SceneFileValidationTests(TestPaths paths)
{
    [Fact]
    public void Parse_NegativeChildCount_Throws()
    {
        var data = BuildMinimalScene(0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(48), -1);

        var exception = Assert.Throws<InvalidDataException>(() => Ps2SceneFile.Parse(data));

        Assert.Equal("Mesh 0x12345678 has invalid child count -1.", exception.Message);
    }

    [Fact]
    public void Parse_NegativeVertexCount_Throws()
    {
        var data = BuildMinimalScene(-1);

        var exception = Assert.Throws<InvalidDataException>(() => Ps2SceneFile.Parse(data));

        Assert.Equal("Mesh 0x12345678 has invalid vertex count -1.", exception.Message);
    }

    [Fact]
    public void Parse_VertexCountBeyondTheFile_ThrowsBeforeSizingVertices()
    {
        var data = BuildMinimalScene(int.MaxValue);

        var exception = Assert.Throws<InvalidDataException>(() => Ps2SceneFile.Parse(data));

        Assert.Equal("Mesh 0x12345678 has invalid vertex count 2147483647.", exception.Message);
    }

    [Fact]
    public void Parse_MaterialCountBeyondTheFile_ThrowsBeforeSizingMaterials()
    {
        var data = BuildMinimalScene(0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), int.MaxValue);

        var exception = Assert.Throws<InvalidDataException>(() => Ps2SceneFile.Parse(data));

        Assert.Equal("Invalid material count 2147483647 with 104 bytes left.", exception.Message);
    }

    [Fact]
    public void Parse_ZeroVertexCount_ReturnsEmptyMesh()
    {
        var scene = Ps2SceneFile.Parse(BuildMinimalScene(0));

        var group = Assert.Single(scene.MeshGroups);
        var mesh = Assert.Single(group.Meshes);
        Assert.Empty(mesh.Vertices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Parse_TellsTheTextureCoordinatesOfASkinFromWhereTheFileEnds(bool hasFloats)
    {
        var scene = Ps2SceneFile.Parse(BuildSkin(hasFloats));

        var vertices = Assert.Single(Assert.Single(scene.MeshGroups).Meshes).Vertices;
        Assert.Equal(3, vertices.Length);
        Assert.All(vertices, static vertex =>
        {
            Assert.Equal((0.25f, 0.5f), (vertex.U, vertex.V));
            Assert.Equal((1f, 2f, 3f), (vertex.Position.X, vertex.Position.Y, vertex.Position.Z));
        });
    }

    [CorpusFact]
    public void Parse_ReadsEveryModelOfTheDemoOnUndergroundsDisc()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var demo = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName("Tony Hawk's Underground (2003-10-2, PS2 - Final)"), "MTX");
        Assert.SkipUnless(Directory.Exists(demo), "The demo is unavailable.");
        var (count, negative, outside) = (0, 0, 0);
        foreach (var data in new[] { "*.skin.ps2", "*.mdl.ps2" }.SelectMany(kind => Directory.EnumerateFiles(demo, kind, SearchOption.AllDirectories))
                     .Select(File.ReadAllBytes).Where(Ps2SceneFile.IsPs2Scene))
        {
            count++;
            foreach (var mesh in Ps2SceneFile.Parse(data).MeshGroups.SelectMany(static group => group.Meshes)
                         .Where(static mesh => (mesh.MeshFlags & Ps2MeshFlags.Skinned) != 0))
            {
                // Weights below zero and corners far outside the stored sphere are those of a wrong layout.
                negative += mesh.Vertices.Count(static vertex => Math.Min(vertex.BoneWeight0, Math.Min(vertex.BoneWeight1, vertex.BoneWeight2)) < -0.01f);
                var (middle, radius) = (new System.Numerics.Vector3(mesh.BoundingSphere.X, mesh.BoundingSphere.Y, mesh.BoundingSphere.Z), mesh.BoundingSphere.W);
                outside += mesh.Vertices.Count(vertex => System.Numerics.Vector3.Distance(vertex.Position, middle) > radius + 0.5f);
            }
        }

        Assert.Equal((709, 0, 0), (count, negative, outside));
    }

    // One mesh of a skin with three corners and an empty table of parts.
    private static byte[] BuildSkin(bool hasFloats)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var word in new[] { 5, 6, 1, 0, 1, 1, 0x11, 1, 0x22, 0, 0, 0, 0 })
        {
            writer.Write(word);
        }

        writer.Write(new byte[16]); // sphere
        writer.Write(0x33); // material
        writer.Write(0x17); // texture, colours, normals, skinned
        writer.Write(new byte[40 + 8]); // bounds, pass and material name
        writer.Write(3);
        for (var i = 0; i < 3; i++)
        {
            if (hasFloats)
            {
                writer.Write(0.25f);
                writer.Write(0.5f);
            }
            else
            {
                writer.Write((short)1024);
                writer.Write((short)2048);
            }

            writer.Write(0x80808080);
            writer.Write(new byte[4 + 4 + 4]); // normal, weights, joints
            foreach (var place in new short[] { 16, 32, 48, 0 })
            {
                writer.Write(place);
            }
        }

        writer.Write(0);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildMinimalScene(int vertexCount)
    {
        var data = new byte[120];
        BinaryPrimitives.WriteInt32LittleEndian(data, 3); // material version
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 4); // mesh version
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 1); // vertex version
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 0); // materials
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1); // mesh groups
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 1); // total meshes
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 0xAABBCCDD); // group checksum
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), 1); // group meshes
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 0x12345678); // mesh checksum
        // LODs, hierarchy, children, sphere, material, flags, and bounds remain zero.
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(116), vertexCount);
        return data;
    }
}
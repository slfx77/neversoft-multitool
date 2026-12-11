// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DhjWiiBlendPlacementTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectPackageUsesWorldMatricesOnlyForWiiCourseWithoutMutatingLocalInstances(bool isWiiCourse)
    {
        var document = CreateDocument(isWiiCourse);
        var localTransforms = document.Nodes.Select(static node => node.Transform).ToArray();
        var children = document.Nodes.Select(static node => node.ChildNodeIndices.ToArray()).ToArray();
        var roots = document.Scenes[0].RootNodeIndices.ToArray();
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        var vertices = primitive.Vertices.ToArray();
        var indices = primitive.Indices.ToArray();

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "startup-instances.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var nodes = manifest.RootElement.GetProperty("Nodes");
        Assert.Equal(4, nodes.GetArrayLength());
        Assert.Single(manifest.RootElement.GetProperty("Meshes").EnumerateArray());

        for (var root = 0; root < document.Nodes.Count; root += 2)
        {
            var part = root + 1;
            Assert.Equal(localTransforms[root], ReadMatrix(nodes[root]));
            var expected = isWiiCourse
                ? localTransforms[part] * localTransforms[root]
                : localTransforms[part];
            var actual = ReadMatrix(nodes[part]);
            Assert.Equal(expected, actual);
            Assert.Equal(0, nodes[part].GetProperty("MeshIndex").GetInt32());
            Assert.Equal(part, Assert.Single(nodes[root].GetProperty("ChildNodeIndices")
                .EnumerateArray()).GetInt32());

            // Independent point composition also catches a transpose or reversed multiplication order.
            var localPoint = Vector3.Transform(vertices[1].Position, localTransforms[part]);
            var expectedPoint = isWiiCourse
                ? Vector3.Transform(localPoint, localTransforms[root])
                : localPoint;
            Assert.InRange(Vector3.Distance(expectedPoint, Vector3.Transform(vertices[1].Position, actual)),
                0f, .0001f);
        }
        if (isWiiCourse)
        {
            Assert.NotEqual(ReadMatrix(nodes[1]), ReadMatrix(nodes[3]));
            Assert.NotEqual(localTransforms[1], ReadMatrix(nodes[1]));
            Assert.NotEqual(localTransforms[3], ReadMatrix(nodes[3]));
        }

        Assert.Equal(localTransforms, document.Nodes.Select(static node => node.Transform));
        Assert.Equal(roots, document.Scenes[0].RootNodeIndices);
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            Assert.Equal(children[index], document.Nodes[index].ChildNodeIndices);
        }
        Assert.Equal(vertices, primitive.Vertices);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(0, document.Nodes[1].MeshIndex);
        Assert.Equal(0, document.Nodes[3].MeshIndex);
    }

    private static ModelDocument CreateDocument(bool isWiiCourse)
    {
        var document = new ModelDocument
        {
            Name = "startup-instances",
            SourceKind = ModelSourceKind.XbxScene,
            NativeSource = isWiiCourse ? new DhjWiiCourseNativeSource("z_hk") : null
        };
        var mesh = new ModelMesh { Name = "shared-part" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
            MaterialIndex = 0,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(new Vector3(2f, 3f, 5f), Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2]
        });
        document.Meshes.Add(mesh);
        document.Materials.Add(new RenderMaterial { Name = "base", BaseColor = Vector4.One });
        var first = new ModelNode
        {
            Name = "first-instance",
            Transform = Matrix4x4.CreateRotationY(.7f) * Matrix4x4.CreateTranslation(13f, -7f, 29f)
        };
        first.ChildNodeIndices.Add(1);
        var second = new ModelNode
        {
            Name = "second-instance",
            Transform = Matrix4x4.CreateRotationX(-.4f) * Matrix4x4.CreateRotationZ(.3f)
                * Matrix4x4.CreateTranslation(-19f, 11f, 2f)
        };
        second.ChildNodeIndices.Add(3);
        var partTransform = Matrix4x4.CreateRotationZ(.2f) * Matrix4x4.CreateTranslation(3f, 4f, -2f);
        document.Nodes.Add(first);
        document.Nodes.Add(new ModelNode { Name = "first-part", MeshIndex = 0, Transform = partTransform });
        document.Nodes.Add(second);
        document.Nodes.Add(new ModelNode { Name = "second-part", MeshIndex = 0, Transform = partTransform });
        var scene = new ModelScene { Name = "course" };
        scene.RootNodeIndices.AddRange([0, 2]);
        document.Scenes.Add(scene);
        return document;
    }

    private static Matrix4x4 ReadMatrix(JsonElement node)
    {
        var values = node.GetProperty("Transform").EnumerateArray().Select(static value => value.GetSingle()).ToArray();
        Assert.Equal(16, values.Length);
        return new Matrix4x4(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7],
            values[8], values[9], values[10], values[11],
            values[12], values[13], values[14], values[15]);
    }
}

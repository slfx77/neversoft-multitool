// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Literal game-script framing proof, independent of sector appearance, terrain flags or size.</summary>
public sealed class Thug2XbxParkFocusTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MeasuresOnlyRemainingIndexedMainDrawsWithoutChangingTheDocument(bool inlineClass)
    {
        var document = Create();
        var meshes = document.Meshes.ToArray();
        var nodes = document.Nodes.ToArray();
        var primitives = document.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        var indices = primitives.Select(static primitive => primitive.Indices.ToArray()).ToArray();
        var vertices = primitives.Select(static primitive => primitive.Vertices.ToArray()).ToArray();
        var count = document.TriangleCount;
        var bounds = Thug2XbxParkFocus.Measure(document, Qb(inlineClass ? "inline" : "valid"), "DJ",
            TestContext.Current.CancellationToken);

        Assert.NotNull(bounds);
        Assert.Equal(new Vector3(10, 20, 30), bounds.Minimum);
        Assert.Equal(new Vector3(11, 21, 30), bounds.Maximum);
        Assert.Equal(count, document.TriangleCount);
        Assert.Equal(meshes, document.Meshes);
        Assert.Equal(nodes, document.Nodes);
        for (var index = 0; index < primitives.Length; index++)
        {
            Assert.Equal(indices[index], primitives[index].Indices);
            Assert.Equal(vertices[index], primitives[index].Vertices);
        }
    }

    [Fact]
    public void UsesWorldTransformsAndIgnoresUnreferencedVertices()
    {
        var document = Create();
        var scene = Assert.Single(document.Scenes);
        var parent = new ModelNode { Name = "parent", Transform = Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(100, 0, 0) };
        parent.ChildNodeIndices.AddRange(scene.RootNodeIndices);
        scene.RootNodeIndices.Clear();
        scene.RootNodeIndices.Add(document.Nodes.Count);
        document.Nodes.Add(parent);
        var mesh = Assert.Single(document.Meshes, static value => value.Name == "level__water_looking_course");
        var primitive = Assert.Single(mesh.Primitives);
        mesh.Primitives[0] = new ModelPrimitive
        {
            Name = primitive.Name,
            Vertices = [.. primitive.Vertices, new ModelVertex(new Vector3(float.NaN), default, default, default)],
            Indices = primitive.Indices
        };
        var bounds = Thug2XbxParkFocus.Measure(document, Qb("valid"), "DJ", TestContext.Current.CancellationToken);
        Assert.NotNull(bounds);
        Assert.Equal(new Vector3(120, 40, 60), bounds.Minimum);
        Assert.Equal(new Vector3(122, 42, 60), bounds.Maximum);
    }

    [Theory]
    [InlineData("conditional")]
    [InlineData("extra-call")]
    [InlineData("extra-argument")]
    [InlineData("argument-target")]
    [InlineData("return")]
    [InlineData("unknown-byte")]
    [InlineData("split-call")]
    [InlineData("wrong-call")]
    [InlineData("missing-script")]
    [InlineData("duplicate-script")]
    [InlineData("duplicate-template")]
    [InlineData("duplicate-node")]
    [InlineData("duplicate-class")]
    [InlineData("wrong-class")]
    [InlineData("external-template")]
    [InlineData("cyclic-template")]
    [InlineData("expansion-limit")]
    [InlineData("missing-eof")]
    [InlineData("trailing-bytes")]
    [InlineData("unclosed-array")]
    public void UnsupportedOrAmbiguousProofRetainsTheOrdinaryOverview(string variant)
    {
        var document = Create();
        Assert.Null(Thug2XbxParkFocus.Measure(document, Qb(variant), "DJ", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("foreign-array")]
    [InlineData("missing-composition")]
    [InlineData("duplicate-sector")]
    [InlineData("ambiguous-generated-name")]
    [InlineData("no-matching-sector")]
    [InlineData("no-retained-draw")]
    [InlineData("invalid-index")]
    [InlineData("nonfinite-position")]
    [InlineData("cyclic-graph")]
    public void MissingOrInvalidGeometryProofDoesNotSupplyAPartialFocus(string variant)
    {
        var document = Create(variant);
        Assert.Null(Thug2XbxParkFocus.Measure(document, Qb("valid"), variant == "foreign-array" ? "TR" : "DJ",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationEscapesInsteadOfBecomingAnOptionalMiss()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => Thug2XbxParkFocus.Measure(Create(), Qb("valid"), "DJ", cancellation.Token));
    }

    private static ModelDocument Create(string? variant = null)
    {
        var water = new XbxSector
        {
            Checksum = Key.HashLower(variant == "no-matching-sector" ? "another" : "harmless_name"),
            Name = "authored_water_alias",
            Meshes = [Triangle(10_000), Triangle(-10_000)]
        };
        var course = new XbxSector
        {
            Checksum = variant == "duplicate-sector" ? water.Checksum : Key.HashLower("water_looking_course"),
            Name = variant == "ambiguous-generated-name" ? water.Name : "water_looking_course",
            RigidTransform = Matrix4x4.CreateTranslation(10, 20, 30),
            Meshes = [Triangle(0)]
        };
        var raw = new ParsedScene { Materials = [], Sectors = [water, course], Links = [] };
        var document = ModelDocument.CreateNative("Downhill Jam", ModelSourceKind.XbxScene, new XbxSceneNativeSource(raw, null));
        if (variant != "missing-composition")
        {
            document.NativeMetadata.Add(new Thug2XbxLevelCompositionMetadata("xbox_prx", "thug2_xbox_final_packed_prx",
                "DownhillJam", "DJ.scn.xbx", "DJ_sky.scn.xbx", false));
        }
        XbxGeometryWriter.PopulateXbxScene(document, raw, null, namePrefix: "level__");
        var sky = new ParsedScene { Materials = [], Sectors = [water], Links = [] };
        XbxGeometryWriter.PopulateXbxScene(document, sky, null, namePrefix: "sky__",
            primitiveMetadata: new PsxSkyRenderMetadata());
        var overlay = new ModelMesh { Name = "collision" };
        overlay.Primitives.Add(new ModelPrimitive
        {
            Name = "collision",
            Vertices = [new(new Vector3(-100_000), default, default, default)],
            Indices = [0, 0, 0]
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, overlay.Name, overlay);
        document.NativeMetadata.Add(new CollisionOverlayRenderMetadata("DJ.col.xbx", 1, 1));
        var main = document.Meshes.Last(mesh => mesh.Name == "level__" + course.Name);
        if (variant == "no-retained-draw")
        {
            main.Primitives.Clear();
        }
        if (variant == "invalid-index")
        {
            main.Primitives[0].Indices[0] = int.MaxValue;
        }
        if (variant == "nonfinite-position")
        {
            main.Primitives[0].Vertices[0] = new ModelVertex(new Vector3(float.NaN), default, default, default);
        }
        if (variant == "cyclic-graph")
        {
            document.Nodes[0].ChildNodeIndices.Add(0);
        }
        return document;
    }

    private static XbxMesh Triangle(float offset) => new()
    {
        Vertices =
        [
            new() { Position = new Vector3(offset, 0, 0) },
            new() { Position = new Vector3(offset + 1, 0, 0) },
            new() { Position = new Vector3(offset, 1, 0) }
        ],
        FaceIndices = [0, 1, 2],
        IsPreTriangulated = true
    };

    private static byte[] Qb(string variant)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        void Emit(T type) => writer.Write((byte)type);
        void Name(string name)
        {
            Emit(T.Name);
            writer.Write(Key.HashLower(name));
        }
        void Field(string name, string value)
        {
            Name(name);
            Emit(T.Equals);
            Name(value);
        }
        void Node()
        {
            Emit(T.StartStruct);
            Field("Name", "harmless_name");
            if (variant == "inline")
            {
                Field("Class", "LevelGeometry");
            }
            else
            {
                Name(variant == "external-template" ? "outside" : "local_template");
            }
            Field("TriggerScript", "local_handler");
            Emit(T.EndStruct);
        }
        void Template()
        {
            Name("local_template");
            Emit(T.Equals);
            Emit(T.StartStruct);
            Field("Class", variant == "wrong-class" ? "Restart" : "LevelGeometry");
            if (variant == "duplicate-class")
            {
                Field("Class", "LevelGeometry");
            }
            if (variant == "cyclic-template")
            {
                Name("local_template");
            }
            if (variant == "expansion-limit")
            {
                Name("flags12");
            }
            Name("CreatedAtStart");
            Field("CollisionMode", "Geometry");
            Emit(T.EndStruct);
            Emit(T.EndOfLine);
        }
        void Handler()
        {
            Emit(T.KeywordScript);
            Name("local_handler");
            Emit(T.EndOfLine);
            if (variant == "conditional")
            {
                Emit(T.KeywordIf);
                Name("gate");
                Emit(T.EndOfLine);
            }
            if (variant == "return")
            {
                Emit(T.KeywordReturn);
            }
            Name(variant == "wrong-call" ? "Sk3_Killskater" : "Sk3_Killskater_Water");
            if (variant == "unknown-byte")
            {
                writer.Write((byte)0xff);
            }
            if (variant == "split-call")
            {
                Emit(T.EndOfLine);
            }
            Name("nodename");
            Emit(T.Equals);
            if (variant == "argument-target")
            {
                Emit(T.Arg);
            }
            Name("restart");
            if (variant == "extra-argument")
            {
                Field("unknown", "parameter");
            }
            Emit(T.EndOfLine);
            if (variant == "extra-call")
            {
                Name("another_function");
                Emit(T.EndOfLine);
            }
            if (variant == "conditional")
            {
                Emit(T.KeywordEndIf);
            }
            Emit(T.KeywordEndScript);
            Emit(T.EndOfLine);
        }
        Name("DJ_NodeArray");
        Emit(T.Equals);
        Emit(T.EndOfLine);
        Emit(T.StartArray);
        Node();
        if (variant == "duplicate-node")
        {
            Node();
        }
        if (variant != "unclosed-array")
        {
            Emit(T.EndArray);
        }
        Emit(T.EndOfLine);
        Template();
        if (variant == "duplicate-template")
        {
            Template();
        }
        if (variant == "expansion-limit")
        {
            for (var index = 0; index <= 12; index++)
            {
                Name("flags" + index);
                Emit(T.Equals);
                Emit(T.StartStruct);
                if (index == 0)
                {
                    Name("CreatedAtStart");
                }
                else
                {
                    Name("flags" + (index - 1));
                    Name("flags" + (index - 1));
                }
                Emit(T.EndStruct);
                Emit(T.EndOfLine);
            }
        }
        if (variant != "missing-script")
        {
            Handler();
        }
        if (variant == "duplicate-script")
        {
            Handler();
        }
        if (variant != "missing-eof")
        {
            Emit(T.EndOfFile);
        }
        if (variant == "trailing-bytes")
        {
            writer.Write((byte)1);
        }
        return bytes.ToArray();
    }
}

using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GltfSkinnedTopologyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SkinKeepsSecondUvSeamsWithoutInventingUv1OnAdjacentDraws(int layout)
    {
        var document = CreateDocument(layout);
        var mesh = document.Meshes[0];
        var original = mesh.Primitives[0];
        var vertices = original.Vertices;
        var uvs = new Vector2[] { new(-.25f, .125f), Vector2.UnitX, Vector2.UnitY, new(1.75f, .375f) };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "overlaid", MaterialIndex = original.MaterialIndex,
            Vertices = [vertices[3], vertices[4], vertices[5], vertices[3]], Indices = [0, 1, 2, 3, 2, 1],
            SecondaryTexCoords = uvs,
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences = Enumerable.Repeat(ModelBoneInfluences.Single(1), 4).ToArray()
            }
        });

        var model = Export(document, 5);
        var draws = model.LogicalMeshes.SelectMany(m => m.Primitives).ToArray();
        Assert.Equal(2, draws.Length);
        Assert.Null(draws[0].GetVertexAccessor("TEXCOORD_1"));
        var overlay = draws[1];
        var uv1 = overlay.GetVertexAccessor("TEXCOORD_1");
        Assert.Equal(EncodingType.FLOAT, uv1.Encoding);
        var indices = overlay.GetIndices().Select(i => (int)i).ToArray();
        Assert.Equal(new[] { uvs[0], uvs[1], uvs[2], uvs[3], uvs[2], uvs[1] },
            indices.Select(i => uv1.AsVector2Array()[i]).ToArray());
        Assert.Equal(vertices[3].TexCoord, overlay.GetVertexAccessor("TEXCOORD_0").AsVector2Array()[indices[3]]);
        Assert.All(overlay.GetVertexAccessor("JOINTS_0").AsVector4Array(), joints => Assert.Equal(1f, joints.X));
        Assert.All(overlay.GetVertexAccessor("WEIGHTS_0").AsVector4Array(), weights => Assert.Equal(1f, weights.X));
        if (layout == 1)
            Assert.Equal(vertices[3].PsxPacketColor!.Value,
                overlay.GetVertexAccessor("_PSX_COLOR_0").AsVector4Array()[indices[3]]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OutfitBindsExportAsDistinctSkinsOnTheSameJoints(int layout)
    {
        var document = CreateDocument(layout);
        var mesh = document.Meshes[0];
        var original = mesh.Primitives[0];
        var alternate = Matrix4x4.CreateTranslation(.125f, 0, 0);
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "outfit",
            MaterialIndex = original.MaterialIndex,
            Vertices = original.Vertices,
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences = original.Skin!.Influences,
                InverseBindMatrices = [Matrix4x4.Identity, alternate, Matrix4x4.Identity]
            }
        });

        var model = Export(document, 4);
        Assert.Equal(2, model.LogicalSkins.Count);
        var binds = model.LogicalSkins.Select(skin => skin.GetJoint(1)).ToArray();
        Assert.Same(binds[0].Item1, binds[1].Item1);
        Assert.Contains(binds, joint => joint.Item2 == Matrix4x4.Identity);
        Assert.Contains(binds, joint => joint.Item2 == alternate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BuildGlbBytes_CoincidentLocalVerticesKeepTopologyAttributesAndMaterialOrder(int layout)
    {
        var document = CreateDocument(layout);
        var source = document.Meshes[0].Primitives[0];
        var originalVertices = source.Vertices.ToArray();
        document.Meshes[0].Primitives.Add(new ModelPrimitive
        {
            Name = "same_material",
            MaterialIndex = 0,
            Vertices = source.Vertices,
            Indices = [2, 1, 0],
            Skin = source.Skin
        });
        document.Materials.Add(new RenderMaterial { Name = "second_material" });
        document.Meshes[0].Primitives.Add(new ModelPrimitive
        {
            Name = "other_material",
            MaterialIndex = 1,
            Vertices = source.Vertices,
            Indices = [3, 4, 5],
            Skin = source.Skin
        });

        var model = Export(document, 5);

        var mesh = Assert.Single(model.LogicalMeshes);
        Assert.Equal("ordered_skin", mesh.Name);
        Assert.Equal(2, mesh.Primitives.Count);
        var primitive = Assert.Single(mesh.Primitives, value => value.Material.Name == "first_material");
        Assert.Equal(PrimitiveType.TRIANGLES, primitive.DrawPrimitiveType);
        Assert.Equal(4, primitive.GetTriangleIndices().Count());
        Assert.Single(mesh.Primitives.Single(value => value.Material.Name == "second_material").GetTriangleIndices());
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var normals = primitive.GetVertexAccessor("NORMAL").AsVector3Array();
        var colors = primitive.GetVertexAccessor("COLOR_0").AsVector4Array();
        var texCoords = primitive.GetVertexAccessor("TEXCOORD_0").AsVector2Array();
        var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
        var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
        var indices = primitive.IndexAccessor!.AsIndicesArray();
        int[] expectedOrder = [3, 4, 5, 0, 1, 2, 3, 5, 4, 2, 1, 0];
        var skin = Assert.Single(model.LogicalSkins);
        Assert.Equal(3, skin.JointsCount);
        for (var corner = 0; corner < expectedOrder.Length; corner++)
        {
            var sourceIndex = expectedOrder[corner];
            var index = checked((int)indices[corner]);
            var expected = source.Vertices[sourceIndex];
            Assert.Equal(expected.Position, positions[index]);
            Assert.Equal(expected.Normal, normals[index]);
            Assert.InRange(Vector4.Distance(expected.Color, colors[index]), 0f, 4e-5f);
            Assert.Equal(expected.TexCoord, texCoords[index]);
            var expectedInfluences = source.Skin!.Influences[sourceIndex];
            for (var joint = 0; joint < 3; joint++)
            {
                var actualWeight = 0f;
                for (var lane = 0; lane < 4; lane++)
                {
                    if ((int)joints[index][lane] == joint)
                    {
                        actualWeight += weights[index][lane];
                    }
                }

                var expectedWeight = expectedInfluences.Joint0 == joint ? expectedInfluences.Weight0 : 0f;
                if (expectedInfluences.Joint1 == joint)
                {
                    expectedWeight += expectedInfluences.Weight1;
                }

                Assert.Equal(expectedWeight, actualWeight);
            }

            if (layout > 0)
            {
                Assert.Equal(expected.PsxPacketColor!.Value,
                    primitive.GetVertexAccessor(PsxAnimatedVertexColor1Texture1.ColorAttributeName)
                        .AsVector4Array()[index]);
                var flags = primitive.GetVertexAccessor(PsxAnimatedVertexColor1Texture1.FlagsAttributeName)
                    .AsVector4Array()[index];
                Assert.Equal(expected.ColourPulseChannel, PsxGltfVertexCarriers.DecodeOneBasedPulseChannel(flags.W));
            }

            if (layout == 2)
            {
                Assert.Equal(expected.TextureWibble, PsxGltfVertexCarriers.DecodeTextureWibble(
                    primitive.GetVertexAccessor(PsxAnimatedVertexColor1Texture1.MotionAttributeName)
                        .AsVector2Array()[index],
                    primitive.GetVertexAccessor(PsxAnimatedVertexColor1Texture1.WaveAttributeName)
                        .AsVector2Array()[index],
                    primitive.GetVertexAccessor(PsxAnimatedVertexColor1Texture1.SizeAttributeName)
                        .AsVector2Array()[index]));
            }
        }

        // All three raw positions are exactly zero, but joint transforms produce area.
        var posed = new Vector3[3];
        for (var corner = 0; corner < 3; corner++)
        {
            var index = checked((int)indices[corner + 3]);
            Assert.Equal(Vector3.Zero, positions[index]);
            for (var lane = 0; lane < 4; lane++)
            {
                var (node, inverseBind) = skin.GetJoint((int)joints[index][lane]);
                posed[corner] += Vector3.Transform(positions[index], inverseBind * node.WorldMatrix) *
                                 weights[index][lane];
            }
        }

        Assert.True(Vector3.Cross(posed[1] - posed[0], posed[2] - posed[0]).LengthSquared() > 0f);
        Assert.Equal(originalVertices, source.Vertices);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BuildGlbBytes_CoincidentEqualInfluencesAreNotCountedAsTriangles(int layout)
    {
        var document = CreateDocument(layout);
        var source = document.Meshes[0].Primitives[0];
        Array.Fill(source.Skin!.Influences, ModelBoneInfluences.Single(0));

        var model = Export(document, 2);

        Assert.Equal(2, Assert.Single(Assert.Single(model.LogicalMeshes).Primitives).GetTriangleIndices().Count());
    }

    [Fact]
    public void Adapter_OrdinaryVerticesAndDeduplicationMatchStockTriangleBuilderForAllLayouts()
    {
        AssertOrdinaryParity(
            new HighPrecisionVertexColor1Texture1(new Vector4(.2f, .3f, .4f, .7f), new Vector2(.2f, .6f)));
        var vertex = CreateDocument(2).Meshes[0].Primitives[0].Vertices[0];
        AssertOrdinaryParity(new PsxOverbrightVertexColor1Texture1(vertex));
        AssertOrdinaryParity(new PsxAnimatedVertexColor1Texture1(vertex));
    }

    [Fact]
    public void Adapter_CloneKeepsCoincidentTopologyAndIndependentExtras()
    {
        var adapter = new GltfSkinnedMeshBuilder<VertexColor1Texture1>("clone")
        {
            Extras = new JsonObject { ["tag"] = 17 }
        };
        var material = new MaterialBuilder("original");
        var primitive = adapter.UsePrimitive(material);
        Assert.True(adapter.AddSkinnedTriangle(primitive,
            MakeVertex(Vector3.Zero, 0, default(VertexColor1Texture1)),
            MakeVertex(Vector3.Zero, 1, default(VertexColor1Texture1)),
            MakeVertex(Vector3.Zero, 2, default(VertexColor1Texture1))));

        var clone = ((IMeshBuilder<MaterialBuilder>)adapter).Clone(_ => new MaterialBuilder("cloned"));

        var original = Assert.Single(((IMeshBuilder<MaterialBuilder>)adapter).Primitives);
        var cloned = Assert.Single(clone.Primitives);
        Assert.Equal("clone", clone.Name);
        Assert.Equal("cloned", cloned.Material.Name);
        Assert.Equal(original.GetIndices(), cloned.GetIndices());
        Assert.Equal(original.Vertices, cloned.Vertices);
        Assert.Equal(17, clone.Extras!["tag"]!.GetValue<int>());
        Assert.NotSame(adapter.Extras, clone.Extras);
        clone.Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Adapter_MalformedCornerRejectsBeforeInsertingAnyVertices(int badCorner)
    {
        var adapter = new GltfSkinnedMeshBuilder<VertexColor1Texture1>("invalid");
        var stock = new MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexJoints4>("invalid");
        var material = new MaterialBuilder("material");
        var target = adapter.UsePrimitive(material);
        var expected = stock.UsePrimitive(material);
        var corners = new[]
        {
            MakeVertex(Vector3.Zero, 0, default(VertexColor1Texture1)),
            MakeVertex(Vector3.UnitX, 1, default(VertexColor1Texture1)),
            MakeVertex(Vector3.UnitY, 2, default(VertexColor1Texture1))
        };
        corners[badCorner] = MakeVertex(new Vector3(float.NaN, 0f, 0f), 0, default(VertexColor1Texture1));
        var preprocessor = adapter.VertexPreprocessor;

        Assert.Equal((-1, -1, -1), expected.AddTriangle(corners[0], corners[1], corners[2]));
        Assert.False(adapter.AddSkinnedTriangle(target, corners[0], corners[1], corners[2]));

        Assert.Empty(expected.Vertices);
        Assert.Empty(target.Vertices);
        Assert.True(((IMeshBuilder<MaterialBuilder>)adapter).IsEmpty);
        Assert.Same(preprocessor, adapter.VertexPreprocessor);
    }

    [Fact]
    public void Adapter_ValidationThrowsBeforeCheckingCoincidentEdges()
    {
        var adapter = new GltfSkinnedMeshBuilder<VertexColor1Texture1>("invalid");
        var stock = new MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexJoints4>("invalid");
        adapter.VertexPreprocessor.SetValidationPreprocessors();
        stock.VertexPreprocessor.SetValidationPreprocessors();
        var material = new MaterialBuilder("material");
        var target = adapter.UsePrimitive(material);
        var expected = stock.UsePrimitive(material);
        var a = MakeVertex(Vector3.Zero, 0, default(VertexColor1Texture1));
        var c = new VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexJoints4>(
            new VertexPositionNormal(Vector3.UnitY, new Vector3(float.NaN, 0f, 0f)),
            default, new VertexJoints4((0, 1f)));

        var stockError = Record.Exception(() => expected.AddTriangle(a, a, c));
        var adapterError = Record.Exception(() => adapter.AddSkinnedTriangle(target, a, a, c));

        Assert.NotNull(stockError);
        Assert.NotNull(adapterError);
        Assert.Equal(stockError.GetType(), adapterError.GetType());
        Assert.Equal(stockError.Message, adapterError.Message);
        Assert.Empty(target.Vertices);
        Assert.True(((IMeshBuilder<MaterialBuilder>)adapter).IsEmpty);
    }

    private static void AssertOrdinaryParity<TMaterial>(TMaterial materialFragment)
        where TMaterial : struct, IVertexMaterial
    {
        var adapter = new GltfSkinnedMeshBuilder<TMaterial>("parity");
        var stock = new MeshBuilder<VertexPositionNormal, TMaterial, VertexJoints4>("parity");
        var material = new MaterialBuilder("material");
        var target = adapter.UsePrimitive(material);
        var expected = stock.UsePrimitive(material);
        var origin = MakeVertex(Vector3.Zero, 0, materialFragment);
        var horizontal = MakeVertex(Vector3.UnitX, 1, materialFragment);
        var vertical = MakeVertex(Vector3.UnitY, 2, materialFragment);
        expected.AddTriangle(origin, horizontal, vertical);
        expected.AddTriangle(a: origin, b: vertical, c: horizontal);
        Assert.True(adapter.AddSkinnedTriangle(target, origin, horizontal, vertical));
        Assert.True(adapter.AddSkinnedTriangle(target, a: origin, b: vertical, c: horizontal));
        var actual = Assert.Single(((IMeshBuilder<MaterialBuilder>)adapter).Primitives);
        Assert.Equal(expected.Triangles, actual.Triangles);
        Assert.Equal(((IPrimitiveReader<MaterialBuilder>)expected).Vertices, actual.Vertices);
        Assert.Empty(actual.Points);
        Assert.Empty(actual.Lines);
        Assert.Equal(3, actual.VerticesPerPrimitive);
        adapter.Validate();
    }

    private static VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> MakeVertex<TMaterial>(
        Vector3 position, int joint, TMaterial material) where TMaterial : struct, IVertexMaterial
    {
        return new VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4>(
            new VertexPositionNormal(position, Vector3.UnitZ), material, new VertexJoints4((joint, 1f)));
    }

    private static ModelRoot Export(ModelDocument document, int expectedTriangles)
    {
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(expectedTriangles, triangles);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes, false);
        return ModelRoot.ReadGLB(stream);
    }

    private static ModelDocument CreateDocument(int layout)
    {
        var document = new ModelDocument { Name = "coincident_skin", PreserveVertexNormals = true };
        var skeleton = new ModelSkeleton { Name = "joints" };
        Vector3[] offsets = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        for (var i = 0; i < offsets.Length; i++)
        {
            skeleton.Bones.Add(new ModelBone
            {
                Name = $"joint_{i}",
                LocalTransform = Matrix4x4.CreateTranslation(offsets[i]),
                InverseBindMatrix = Matrix4x4.Identity
            });
        }

        document.Skeletons.Add(skeleton);
        document.Materials.Add(new RenderMaterial { Name = "first_material" });
        Vector3[] positions =
            [Vector3.Zero, Vector3.Zero, Vector3.Zero, new(2f, 0f, 0f), new(3f, 0f, 0f), new(2f, 1f, 0f)];
        var vertices = positions.Select((position, index) => new ModelVertex(
            position, Vector3.UnitZ, new Vector4((index + 1) / 8f, .25f, .5f, 1f), new Vector2(index / 8f, .25f))
        {
            PsxPacketColor = layout > 0 ? new Vector4(.75f, .5f, .25f, 1f) : null,
            PsxPrimitiveFlags = layout > 0 ? Vector3.One : Vector3.Zero,
            ColourPulseChannel = layout > 0 ? index + 1 : 0,
            TextureWibble = layout == 2 ? new ModelTextureWibble(4096, -2048, 595, 7, 3, 11, 9, 64, 128) : null
        }).ToArray();
        var mesh = new ModelMesh { Name = "ordered_skin" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "interleaved",
            MaterialIndex = 0,
            Vertices = vertices,
            Indices = [3, 4, 5, 0, 1, 2, 3, 5, 4],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences =
                [
                    ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(1),
                    new ModelBoneInfluences(0, 2, 0, 0, .25f, .75f, 0f, 0f),
                    ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)
                ]
            }
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
        return document;
    }
}

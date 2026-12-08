// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks native admission of a PS1 v4 sprite mesh through the production writer: the board of Spider-Man final
///     l3a1a_o mesh 4 is admitted with its corner sources as two more vertex streams and the build's expansion
///     constants in the scene, and everything whose expansion is not established stays refused with its own reason.
///     The same board in a v3 file is admitted as a v3 packet scene with Apocalypse's constants.
/// </summary>
public sealed class PsxV4SpriteCornerSceneAdapterTests
{
    private const string Identity = "archive:7::occurrence:12::board.PSX";
    private const uint TextureHash = 0x12345678;
    private const string ExistingRefusal = "Source sprites and stitched references require their existing PSX presentation.";

    /// <summary>The constants Spider-Man final's executable gives.</summary>
    private static readonly PsxSpriteExpansion Expansion = new(10485, 6553, 4096);

    /// <summary>The constants Apocalypse's executable gives: row 0 stretched by 8/5.</summary>
    private static readonly PsxSpriteExpansion ApocalypseExpansion = new(10485, 8, 5);

    /// <summary>
    ///     The writer records, beside the axis descriptor, what each of the six emitted vertices is expanded from, and
    ///     leaves every position the head-on bake the exports draw.
    /// </summary>
    [Fact]
    public void TheWriterRecordsCornerSourcesAndLeavesTheBake()
    {
        var primitive = Assert.Single(Assert.Single(Fixture().Meshes).Primitives);

        Assert.Single(primitive.NativeMetadata.OfType<PsxAxialBillboardMetadata>());
        var metadata = Assert.Single(primitive.NativeMetadata.OfType<PsxSpriteCornerMetadata>());
        Assert.Null(metadata.ItemRefusal);
        Assert.Equal(6, primitive.Vertices.Length);
        Assert.Equal(6, metadata.Corners.Count);
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            var corner = Source(metadata, index);
            var across = Vector3.Normalize(Vector3.Cross(corner.Mate - corner.Anchor, Vector3.UnitZ));
            var bake = corner.Anchor + PsxSpriteVertexResolver.VerticalAxisWidthFactor * corner.HalfWidth * across;
            Assert.InRange(Vector3.Distance(bake, primitive.Vertices[index].Position), 0f, 1e-3f);
        }

        // The quad over corners 4 to 7 is emitted as the triangles (4, 6, 5) and (5, 6, 7).
        Assert.Equal(new PsxSpriteCornerSource(new Vector3(0f, -529 / 2.25f, 0f), new Vector3(0f, 528 / 2.25f, 0f), 400f),
            Source(metadata, 0));
        Assert.Equal(new PsxSpriteCornerSource(new Vector3(0f, 528 / 2.25f, 0f), new Vector3(0f, -529 / 2.25f, 0f),
            -898 / 2.25f), Source(metadata, 1));
    }

    /// <summary>
    ///     An unrotated board in a build with expansion constants is admitted: packet colour and flags, then the
    ///     anchor stream (position and half-width) and the mate stream (position and one), the constants in the
    ///     scene's extras, and positions that are still the bake.
    /// </summary>
    [Fact]
    public void AnUnrotatedBoardIsAdmittedWithItsCornerSources()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture();
        var positions = source.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Position).ToArray();

        var scene = Adapt(source);

        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        string[] semantics =
        [
            "neversoft.psx.v4.packet-color", "neversoft.psx.v4.primitive-flags", PsxSpriteCornerStreams.AnchorSemantic,
            PsxSpriteCornerStreams.MateSemantic
        ];
        Assert.Equal(semantics, primitive.Attributes.Select(static attribute => attribute.Semantic));
        Assert.Equal("neversoft.psx.v4.sprite-anchor", PsxSpriteCornerStreams.AnchorSemantic);
        Assert.Equal("neversoft.psx.v4.sprite-mate", PsxSpriteCornerStreams.MateSemantic);
        Assert.Equal(6, primitive.Vertices.Count);
        Assert.Equal(positions, primitive.Vertices.Select(static vertex => vertex.Position));
        Assert.All(primitive.Attributes.Skip(2), attribute =>
        {
            Assert.Equal(SceneAttributeComponentType.Float32, attribute.ComponentType);
            Assert.Equal(4, attribute.Components);
            Assert.Equal(6, attribute.Count);
        });
        Assert.Equal(new Vector4(0f, -529 / 2.25f, 0f, 400f), ReadTuple(primitive.Attributes[2], 0));
        Assert.Equal(new Vector4(0f, 528 / 2.25f, 0f, 1f), ReadTuple(primitive.Attributes[3], 0));
        Assert.Equal(new Vector4(0f, 528 / 2.25f, 0f, -898 / 2.25f), ReadTuple(primitive.Attributes[2], 1));
        Assert.Equal(new Vector4(0f, -529 / 2.25f, 0f, 1f), ReadTuple(primitive.Attributes[3], 1));

        Assert.Contains(PsxSpriteCornerScene.ExtrasKey, scene.ExtrasJson, StringComparison.Ordinal);
        Assert.Equal(Expansion, PsxSpriteCornerScene.ReadScene(scene));
        PsxV6StaticSceneAdapter.ValidateV4Scene(scene, token);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateV3Scene(scene, token));
    }

    /// <summary>
    ///     The game expands corners only for an item whose three angles are zero and whose flag 0x200 is clear. Any
    ///     one angle, the third alone included, and the flag each refuse the mesh and name the object.
    /// </summary>
    /// <param name="angleX">The item's angle at +16.</param>
    /// <param name="angleY">The item's angle at +18.</param>
    /// <param name="angleZ">The item's angle at +20.</param>
    /// <param name="itemFlags">The item's flags.</param>
    /// <param name="expected">Text the reason must contain.</param>
    [Theory]
    [InlineData((short)1, (short)0, (short)0, 0u, "rotated sprite item (angles 1, 0, 0)")]
    [InlineData((short)0, (short)1, (short)0, 0u, "rotated sprite item (angles 0, 1, 0)")]
    [InlineData((short)0, (short)0, (short)1, 0u, "rotated sprite item (angles 0, 0, 1)")]
    [InlineData((short)0, (short)0, (short)0, 0x200u, "item flag 0x200")]
    public void ARotatedItemAndAnItemWithFlag0X200StayRefused(short angleX, short angleY, short angleZ, uint itemFlags,
        string expected)
    {
        var source = Fixture(angleX, angleY, angleZ, itemFlags);

        var reason = Refusal(source);

        Assert.StartsWith("Object 0 places sprite mesh 0", reason, StringComparison.Ordinal);
        Assert.Contains(expected, reason, StringComparison.Ordinal);
        // The writer gave the primitive the same verdict, for a mesh whose file admission does not read.
        Assert.Equal(reason, Assert.Single(source.Meshes[0].Primitives[0].NativeMetadata
            .OfType<PsxSpriteCornerMetadata>()).ItemRefusal);
    }

    /// <summary>
    ///     A document can hold meshes of files whose object records admission does not read. The verdict the writer
    ///     recorded on the primitive still refuses such an item.
    /// </summary>
    [Fact]
    public void TheWritersVerdictRefusesAnItemAdmissionDoesNotRead()
    {
        var source = Fixture(angleY: 1);
        var file = ((PsxNativeSource)source.NativeSource!).File;
        file.Objects[0] = new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 };

        Assert.Contains("rotated sprite item (angles 0, 1, 0)", Refusal(source), StringComparison.Ordinal);
    }

    /// <summary>A build whose executable does not establish the expansion constants keeps its sprites refused.</summary>
    [Fact]
    public void ABuildWithoutExpansionConstantsStaysRefused()
    {
        Assert.Equal(PsxSpriteCornerAdmission.MissingExpansionReason, Refusal(Fixture(expansion: false)));
    }

    /// <summary>
    ///     Stitch vertex types stay refused in a static v4 file: beside sprite corners, with the reason naming the
    ///     vertex, and in a mesh without corners, with the reason they always had.
    /// </summary>
    /// <param name="type">The vertex type given to vertex 0.</param>
    /// <param name="corners">Whether the mesh keeps its sprite corners.</param>
    [Theory]
    [InlineData((ushort)1, true)]
    [InlineData((ushort)2, true)]
    [InlineData((ushort)1, false)]
    [InlineData((ushort)2, false)]
    public void StitchTypesStayRefusedInAStaticV4File(ushort type, bool corners)
    {
        var source = Fixture();
        var vertices = ((PsxNativeSource)source.NativeSource!).File.Meshes[0].Vertices;
        var first = vertices[0];
        vertices[0] = new PsxVertex
        {
            X = first.X, Y = first.Y, Z = first.Z, Type = type, RawX = first.RawX, RawY = first.RawY, RawZ = first.RawZ
        };
        if (!corners)
        {
            vertices.RemoveRange(4, 4);
        }

        var reason = Refusal(source);

        if (corners)
        {
            Assert.StartsWith("Mesh 0 holds sprite vertices outside the one arrangement", reason, StringComparison.Ordinal);
            Assert.Contains($"Vertex 0 has type 0x{type:X4}", reason, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(ExistingRefusal, reason);
        }
    }

    /// <summary>
    ///     A v3 file's sprite mesh (Apocalypse's sprite handler is word for word Spider-Man's) gets the same corner
    ///     record and is admitted as a v3 packet scene, with the v3 packet streams, the two corner streams and the
    ///     build's constants; a v3 scene does not pass as v4. Without the constants it is refused for that reason.
    /// </summary>
    [Fact]
    public void AV3SpriteMeshIsAdmittedWithTheBuildsConstants()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(revision: 3, constants: ApocalypseExpansion);

        Assert.Single(source.Meshes[0].Primitives[0].NativeMetadata.OfType<PsxSpriteCornerMetadata>());
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token), reason);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        string[] semantics =
        [
            PsxV3PacketAttributes.ColorSemantic, PsxV3PacketAttributes.FlagsSemantic,
            PsxSpriteCornerStreams.AnchorSemantic, PsxSpriteCornerStreams.MateSemantic
        ];
        Assert.Equal(semantics, primitive.Attributes.Select(static attribute => attribute.Semantic));
        Assert.Equal(new Vector4(0f, -529 / 2.25f, 0f, 400f), ReadTuple(primitive.Attributes[2], 0));
        Assert.Equal(ApocalypseExpansion, PsxSpriteCornerScene.ReadScene(scene));
        PsxV6StaticSceneAdapter.ValidateV3Scene(scene, token);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateV4Scene(scene, token));

        var withoutConstants = Fixture(revision: 3, expansion: false);
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(withoutConstants, Identity, out var refused,
            out reason, token));
        Assert.Null(refused);
        Assert.Equal(PsxSpriteCornerAdmission.MissingExpansionReason, reason);
    }

    /// <summary>A node that turns a sprite mesh is refused: the game expands corners only for an item it draws unrotated.</summary>
    [Fact]
    public void ASpriteMeshOnATurnedNodeStaysRefused()
    {
        var source = Fixture();
        var index = source.Nodes.FindIndex(static node => node.MeshIndex == 0);
        var node = source.Nodes[index];
        source.Nodes[index] = new ModelNode
        {
            Name = node.Name, MeshIndex = node.MeshIndex, Transform = Matrix4x4.CreateRotationY(0.5f) * node.Transform
        };

        var reason = Refusal(source);

        Assert.StartsWith($"Node '{node.Name}' places a sprite mesh turned or scaled", reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     A primitive that mixes ordinary positions with corners, and one whose corner record does not match its
    ///     vertices, cannot be drawn by a vertex stage that expands every vertex, so each is refused.
    /// </summary>
    /// <param name="defect">The change made to the writer's corner record.</param>
    /// <param name="expected">Text the reason must contain.</param>
    [Theory]
    [InlineData("position", "Vertex 2 of a sprite primitive is an ordinary position")]
    [InlineData("short", "corner sources must match its vertices one to one")]
    [InlineData("missing", "has no record of what its corners are expanded from")]
    [InlineData("coincident", "Sprite corner 2 has no finite axis")]
    public void AnIncompleteCornerRecordStaysRefused(string defect, string expected)
    {
        var source = Fixture();
        var metadata = source.Meshes[0].Primitives[0].NativeMetadata;
        var slot = metadata.FindIndex(static entry => entry is PsxSpriteCornerMetadata);
        var record = (PsxSpriteCornerMetadata)metadata[slot];
        var corners = record.Corners.ToArray();
        switch (defect)
        {
            case "position":
                corners[2] = null;
                metadata[slot] = record with { Corners = corners };
                break;
            case "short":
                metadata[slot] = record with { Corners = corners[..5] };
                break;
            case "missing":
                metadata.RemoveAt(slot);
                break;
            case "coincident":
                var third = Source(record, 2);
                corners[2] = third with { Mate = third.Anchor };
                metadata[slot] = record with { Corners = corners };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect));
        }

        Assert.Contains(expected, Refusal(source), StringComparison.Ordinal);
    }

    /// <summary>
    ///     A v4 scene primitive passes validation with four attributes only when the third and fourth are exactly the
    ///     anchor and mate streams, with the expansion constants in the scene exactly when such a primitive exists.
    /// </summary>
    /// <param name="defect">The change made to the admitted scene, or "none".</param>
    [Theory]
    [InlineData("none")]
    [InlineData("swapped")]
    [InlineData("wrong-semantic")]
    [InlineData("mate-fourth-not-one")]
    [InlineData("anchor-on-mate")]
    [InlineData("three-attributes")]
    [InlineData("constants-without-sprites")]
    [InlineData("sprites-without-constants")]
    public void FourAttributesPassOnlyAsTheExactSpriteStreams(string defect)
    {
        var token = TestContext.Current.CancellationToken;
        var scene = Adapt(Fixture());
        var primitive = scene.Meshes[0].Primitives[0];
        var count = primitive.Vertices.Count;
        var packet = primitive.Attributes.Take(2);
        var anchor = primitive.Attributes[2];
        var mate = primitive.Attributes[3];
        var withoutConstants = JsonNode.Parse(scene.ExtrasJson!)!.AsObject();
        Assert.True(withoutConstants.Remove(PsxSpriteCornerScene.ExtrasKey));
        SceneAttributeStream[] attributes = defect switch
        {
            "none" or "sprites-without-constants" => [.. packet, anchor, mate],
            "swapped" => [.. packet, mate, anchor],
            "wrong-semantic" =>
            [
                .. packet, Stream("sprite-anchor", "neversoft.psx.v4.sprite-axis", count, anchor.CopyContent()), mate
            ],
            "mate-fourth-not-one" =>
            [
                .. packet, anchor,
                Stream("sprite-mate", PsxSpriteCornerStreams.MateSemantic, count, WithFourth(mate.CopyContent(), 2f))
            ],
            "anchor-on-mate" =>
            [
                .. packet, Stream("sprite-anchor", PsxSpriteCornerStreams.AnchorSemantic, count, mate.CopyContent()),
                mate
            ],
            "three-attributes" => [.. packet, anchor],
            "constants-without-sprites" => [.. packet],
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };
        var extras = defect is "three-attributes" or "sprites-without-constants"
            ? withoutConstants.ToJsonString()
            : scene.ExtrasJson;
        var replacement = new ScenePrimitive(primitive.Name, primitive.Vertices, primitive.Indices,
            primitive.MaterialIndex, SceneColorEncoding.FloatingPoint)
        {
            Attributes = attributes
        };
        var altered = new SharedModelDocument(scene.SourceFormat, scene.Name, scene.Scenes, scene.Nodes,
            [new SceneMesh(scene.Meshes[0].Name, [replacement])], scene.Materials, scene.Images, scene.Samplers,
            sourceIdentity: scene.SourceIdentity, extrasJson: extras);

        if (defect == "none")
        {
            PsxV6StaticSceneAdapter.ValidateV4Scene(altered, token);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateV4Scene(altered, token));
        }
    }

    /// <summary>
    ///     Writes l3a1a_o mesh 4, with one textured quad over its four corners, through the production writer as a
    ///     game whose executable carries the default item light and, unless asked otherwise, the expansion constants.
    /// </summary>
    /// <param name="angleX">The placing item's angle at +16.</param>
    /// <param name="angleY">The placing item's angle at +18.</param>
    /// <param name="angleZ">The placing item's angle at +20.</param>
    /// <param name="itemFlags">The placing item's flags.</param>
    /// <param name="expansion">Whether the build's executable established the expansion constants.</param>
    /// <param name="revision">The file's revision.</param>
    /// <param name="constants">The constants the executable gave, Spider-Man final's unless given.</param>
    /// <returns>The emitted document; its vertices hold model units already, so the file's divisors are one.</returns>
    private static ModelDocument Fixture(short angleX = 0, short angleY = 0, short angleZ = 0, uint itemFlags = 0,
        bool expansion = true, ushort revision = 4, PsxSpriteExpansion? constants = null)
    {
        var file = new PsxMeshFile
        {
            Version = revision,
            ScaleDivisor = 1,
            TranslationDivisor = 1,
            Objects =
            [
                new PsxMeshObject
                {
                    MeshIndex = 0, ParentIndex = -1, Flags = itemFlags, Angles = new PsxItemAngles(angleX, angleY, angleZ)
                }
            ],
            MeshNameHashes = [1],
            TextureHashes = [TextureHash],
            GouraudPalette =
            [
                new Vector4(200f / 255, 128f / 255, 64f / 255, 1), Vector4.One, new Vector4(.25f, .5f, .75f, 1),
                new Vector4(.75f, .25f, .5f, 1)
            ],
            Meshes =
            [
                new PsxMesh
                {
                    Flags = 8u, VertexCount = 8, LodNextMeshIndex = ushort.MaxValue,
                    Vertices = PsxSpriteCornerLayoutTests.L3a1aOMesh4().Vertices,
                    Normals = [new PsxNormal { Z = 1 }],
                    Faces =
                    [
                        new PsxFace
                        {
                            Flags = PsxFaceFlags.TexturePayload | PsxFaceFlags.Gouraud, IsQuad = true, IsTextured = true,
                            IsGouraud = true, TextureHash = TextureHash, Index0 = 4, Index1 = 5, Index2 = 6, Index3 = 7,
                            R = 0, G = 1, B = 2, Mode = 3
                        }
                    ]
                }
            ]
        };
        var profile = new PsxEngineProfile(6, true, expansion ? constants ?? Expansion : null);
        var source = new ModelDocument
        {
            Name = "board",
            SourceKind = ModelSourceKind.Psx,
            PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file, static _ => OpaquePng(), null) { EngineProfile = profile }
        };
        PsxGeometryWriter.PopulatePsx(source, file, static _ => OpaquePng(),
            context: new PsxGeometryWriter.PsxGeometryWriterContext { EngineProfile = profile });
        return source;
    }

    /// <summary>Requires native admission as a v4 packet scene.</summary>
    /// <param name="source">The emitted document.</param>
    /// <returns>The admitted scene.</returns>
    private static SharedModelDocument Adapt(ModelDocument source)
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(source, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        return scene;
    }

    /// <summary>Requires a refusal as a v4 packet scene.</summary>
    /// <param name="source">The emitted document.</param>
    /// <returns>The reason given.</returns>
    private static string Refusal(ModelDocument source)
    {
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.NotNull(reason);
        return reason;
    }

    /// <summary>Reads the corner source the writer recorded for one emitted vertex.</summary>
    private static PsxSpriteCornerSource Source(PsxSpriteCornerMetadata metadata, int index)
    {
        var source = metadata.Corners[index];
        Assert.True(source.HasValue, $"Vertex {index} has no corner source.");
        return source.GetValueOrDefault();
    }

    /// <summary>Reads one four-component Float32 tuple of a stream.</summary>
    private static Vector4 ReadTuple(SceneAttributeStream stream, int index)
    {
        var bytes = stream.GetTupleBytes(index);
        return new Vector4(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]));
    }

    /// <summary>Builds a four-component Float32 vertex stream as the packet adapter does.</summary>
    private static SceneAttributeStream Stream(string name, string semantic, int count, byte[] bytes) => new(name,
        semantic, SceneAttributeDomain.Vertex, SceneAttributeComponentType.Float32, 4, count, bytes);

    /// <summary>Overwrites the fourth component of every tuple.</summary>
    private static byte[] WithFourth(byte[] bytes, float value)
    {
        for (var offset = 12; offset < bytes.Length; offset += 16)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
        }

        return bytes;
    }

    /// <summary>Returns an independently encoded four-pixel opaque RGBA8 PNG.</summary>
    private static byte[] OpaquePng() => Convert.FromHexString("89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001A49444154789C63F828C8FC9FF5BDFC7F6EFDC7FFEF1FE5FD0F0044BD08E35AAC20E50000000049454E44AE426082");
}

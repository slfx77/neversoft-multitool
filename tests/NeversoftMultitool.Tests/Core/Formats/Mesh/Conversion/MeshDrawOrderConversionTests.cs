using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Guards for the DDM/PSX conversion from baked coplanar-layer vertex
///     offsets to draw-order metadata (the worldzone B1 pattern): vertices
///     export at AUTHORED positions, ranked decal splits / detected opaque
///     overlays become their own metadata-carrying meshes, and the PSX
///     semi-transparent lift (deliberately retained — non-rigid, and ST-on-ST
///     order needs the OT tie-break direction pinned first) stays intact.
/// </summary>
public sealed class MeshDrawOrderConversionTests
{
    // ---------------------------------------------------------------- DDM

    [Fact]
    public void DdmPlacedLevel_TextureIndicesDoNotSplitOrDisplaceSourceGeometry()
    {
        var ddm = CreateDdmFile(5, 0);
        var document = new ModelDocument { Name = "ddm_test", SourceKind = ModelSourceKind.DdmPlacedLevel };
        DdmGeometryWriter.PopulateDdmPlacedLevel(document, ddm, null, null, null, null);

        var mesh = Assert.Single(document.Meshes);
        Assert.Equal("ddm_quad", mesh.Name);
        Assert.Equal([0, 1], mesh.Primitives.Select(static primitive => primitive.MaterialIndex));
        Assert.Equal(["split_000", "split_001"], mesh.Primitives.Select(static primitive => primitive.Name));
        Assert.All(mesh.Primitives, static primitive =>
        {
            Assert.Empty(primitive.NativeMetadata);
            Assert.All(primitive.Vertices, static vertex => Assert.Equal(0f, vertex.Position.Z, 6));
        });
    }

    [Fact]
    public void DdmPlacedLevel_FlatBoundsDoNotInventAnOffsetOrPass()
    {
        var ddm = CreateDdmFile(0, 0, 0.5f);
        var document = new ModelDocument { Name = "ddm_flat", SourceKind = ModelSourceKind.DdmPlacedLevel };
        DdmGeometryWriter.PopulateDdmPlacedLevel(document, ddm, null, null, null, null);

        var mesh = Assert.Single(document.Meshes);
        Assert.Equal("ddm_quad", mesh.Name);
        Assert.Equal(2, mesh.Primitives.Count);
        Assert.All(mesh.Primitives, static primitive => Assert.Empty(primitive.NativeMetadata));
        Assert.Equal(Matrix4x4.Identity, Assert.Single(document.Nodes).Transform);
    }

    // ---------------------------------------------------------------- PSX

    [Fact]
    public void Psx_SplitsOpaqueOverlayIntoMetadataMesh_AtAuthoredPositions()
    {
        var file = CreatePsxFile(CreateQuad(10f, 0f, 1), CreateQuad(2f, 0f, 2));
        var document = new ModelDocument { Name = "psx_test", SourceKind = ModelSourceKind.Psx };
        PsxGeometryWriter.PopulatePsx(document, file, null);

        // Object 1's single face is the detected overlay: it becomes its own
        // node/mesh with the __overlay suffix; object 0 keeps its plain name.
        Assert.Contains(document.Nodes, static n => n.Name == "object_000");
        var overlayNode = Assert.Single(document.Nodes, static n => n.Name.Contains("__overlay"));
        var overlayMesh = document.Meshes[overlayNode.MeshIndex!.Value];

        var metadata = Assert.Single(
            overlayMesh.Primitives.Single().NativeMetadata.OfType<MeshDrawOrderMetadata>());
        Assert.Equal(1, metadata.DrawIndex);
        Assert.Equal(1, metadata.PassIndex);

        // Authored plane is y = 0; the old writer lifted overlay verts 0.25
        // along the plane normal. The separation vector now ships as metadata
        // only (magnitude 0.25 along +/-Y).
        foreach (var vertex in overlayMesh.Primitives.Single().Vertices)
        {
            Assert.Equal(0f, vertex.Position.Y, 6);
        }

        var offset = new Vector3(metadata.BlendOffsetX, metadata.BlendOffsetY, metadata.BlendOffsetZ);
        Assert.Equal(0.25f, offset.Length(), 5);
        Assert.Equal(0.25f, MathF.Abs(offset.Y), 5);
    }

    [Fact]
    public void Psx_SemiTransparentFacesKeepTheirLift_AsPerFaceCentroidNodes()
    {
        var file = CreatePsxFile(CreateQuad(4f, 0f, 3, true));
        var document = new ModelDocument { Name = "psx_st", SourceKind = ModelSourceKind.Psx };
        PsxGeometryWriter.PopulatePsx(document, file, null);

        // Re-pinned 2026-08-04: ST faces now export at PRIMITIVE granularity
        // (the PS1 ordering-table unit) as per-face __blend nodes whose origin
        // is the face centroid — three.js sorts transparent objects by the
        // node origin's projected depth, and the shared-mesh export left that
        // origin outside the geometry. The lift itself is unchanged: WORLD
        // position (node translation + re-based vertex) still sits 0.25 glTF
        // units off the authored y = 0 plane along the face normal, and the
        // node origin now sits exactly on the lifted plane.
        var node = Assert.Single(document.Nodes);
        Assert.Contains("__blend", node.Name);
        Assert.DoesNotContain(document.Nodes, static n => n.Name.Contains("__overlay"));
        Assert.Equal(0.25f, MathF.Abs(node.Transform.Translation.Y), 5);
        var mesh = document.Meshes.Single();
        foreach (var vertex in mesh.Primitives.Single().Vertices)
        {
            var world = vertex.Position + node.Transform.Translation;
            Assert.Equal(0.25f, MathF.Abs(world.Y), 5);
        }
    }

    [Fact]
    public void Psx_SemiTransparentSheet_ClearsAnOpaqueOverlayOnItsOwnPlane()
    {
        // The skb1 defect: an opaque decal (draw-order BlendOffset, one step)
        // and a semi-transparent sheet (baked vertex lift, one step) on the
        // SAME authored plane landed exactly coplanar at 0.25 — the two
        // anti-z-fighting mechanisms recreated the fight. The sheet must step
        // over the overlay: base 0.00, overlay 0.25, sheet 0.50.
        var file = CreatePsxFile(
            CreateQuad(10f, 0f, 1), // opaque base
            CreateQuad(4f, 0f, 2), // opaque overlay (rank 1)
            CreateQuad(6f, 0f, 3, true)); // sheet crossing the overlay
        var document = new ModelDocument { Name = "psx_stack", SourceKind = ModelSourceKind.Psx };
        PsxGeometryWriter.PopulatePsx(document, file, null);

        // Overlay: metadata separation only, vertices authored.
        var overlayNode = Assert.Single(document.Nodes, static n => n.Name.Contains("__overlay"));
        var overlayMesh = document.Meshes[overlayNode.MeshIndex!.Value];
        var metadata = Assert.Single(
            overlayMesh.Primitives.Single().NativeMetadata.OfType<MeshDrawOrderMetadata>());
        Assert.Equal(0.25f, MathF.Abs(metadata.BlendOffsetY), 5);
        foreach (var vertex in overlayMesh.Primitives.Single().Vertices)
        {
            Assert.Equal(0f, vertex.Position.Y, 6);
        }

        // Sheet: TWO steps baked, clearing the overlay's one.
        var blendNode = Assert.Single(document.Nodes, static n => n.Name.Contains("__blend"));
        var blendMesh = document.Meshes[blendNode.MeshIndex!.Value];
        foreach (var vertex in blendMesh.Primitives.Single().Vertices)
        {
            var world = vertex.Position + blendNode.Transform.Translation;
            Assert.Equal(0.50f, MathF.Abs(world.Y), 5);
        }
    }

    [Fact]
    public void Psx_SheetAwayFromTheOverlay_KeepsTheSingleStep()
    {
        // Same plane, but the sheet does not reach the overlay: no clearance
        // step. Guards the rule's per-face overlap test against becoming a
        // plane-wide promotion (the union-bounds failure mode).
        var file = CreatePsxFile(
            CreateQuad(20f, 0f, 1),
            CreateQuad(2f, 0f, 2),
            CreateShiftedQuad(4f, 0f, 3, 9f, true));
        var document = new ModelDocument { Name = "psx_apart", SourceKind = ModelSourceKind.Psx };
        PsxGeometryWriter.PopulatePsx(document, file, null);

        var blendNode = Assert.Single(document.Nodes, static n => n.Name.Contains("__blend"));
        var blendMesh = document.Meshes[blendNode.MeshIndex!.Value];
        foreach (var vertex in blendMesh.Primitives.Single().Vertices)
        {
            var world = vertex.Position + blendNode.Transform.Translation;
            Assert.Equal(0.25f, MathF.Abs(world.Y), 5);
        }
    }

    [Fact]
    public void Psx_SemiTransparentLiftMetadata_IsRecordedAndInert()
    {
        // Round-trip provision: the baked lift is recorded on the __blend
        // primitive. It must NOT implement IMeshDrawOrderExtras — the GLB
        // exporter composes any BlendOffset it finds into the node transform
        // and the Blender importer applies it again, either of which would
        // double the already-baked lift.
        var file = CreatePsxFile(CreateQuad(4f, 0f, 3, true));
        var document = new ModelDocument { Name = "psx_lift_meta", SourceKind = ModelSourceKind.Psx };
        PsxGeometryWriter.PopulatePsx(document, file, null);

        var mesh = document.Meshes.Single();
        Assert.Empty(mesh.NativeMetadata.OfType<PsxParkOrderingFace>());
        var lift = Assert.Single(
            mesh.Primitives.Single().NativeMetadata.OfType<PsxSemiTransparentLiftMetadata>());
        Assert.Equal(1, lift.Steps);
        var direction = new Vector3(lift.DirectionX, lift.DirectionY, lift.DirectionZ);
        Assert.Equal(1f, direction.Length(), 4);
        Assert.Equal(1f, MathF.Abs(direction.Y), 4);
        Assert.IsNotAssignableFrom<IMeshDrawOrderExtras>(lift);
    }

    [Fact]
    public void ToDictionary_SerializesTheSemiTransparentLiftWithoutABlendOffsetKey()
    {
        // "blendOffset" is the key import_package.py re-applies at object
        // level; the recorded lift must never travel under it.
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new PsxSemiTransparentLiftMetadata(2, 0f, 1f, 0f));

        Assert.Equal("psx_semi_transparent_lift", dictionary["kind"]);
        Assert.Equal(2, dictionary["steps"]);
        Assert.Equal([0f, 1f, 0f], Assert.IsType<float[]>(dictionary["bakedLiftDirection"]));
        Assert.False(dictionary.ContainsKey("blendOffset"));
        Assert.False(dictionary.ContainsKey("drawIndex"));
    }

    [Fact]
    public void ToDictionary_SerializesGenericDrawOrderKind()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new MeshDrawOrderMetadata(1, 1, 7, 0f, 0.25f));

        Assert.Equal("draw_order", dictionary["kind"]);
        Assert.Equal(1, dictionary["drawIndex"]);
        Assert.Equal(1, dictionary["passIndex"]);
        Assert.Equal(7, dictionary["overlapGroup"]);
        Assert.Equal([0f, 0.25f, 0f], Assert.IsType<float[]>(dictionary["blendOffset"]));
    }

    // ---------------------------------------------------------------- fixtures

    private static DdmFile CreateDdmFile(uint baseDrawOrder, uint decalDrawOrder, float extentZ = 2f)
    {
        return new DdmFile
        {
            Objects =
            [
                new DdmObject
                {
                    Name = "ddm_quad",
                    Checksum = 0xDEADBEAF,
                    BBoxExtentX = 2f,
                    BBoxExtentY = 2f,
                    BBoxExtentZ = extentZ,
                    Materials =
                    [
                        MakeDdmMaterial("base", baseDrawOrder),
                        MakeDdmMaterial("decal", decalDrawOrder)
                    ],
                    Vertices =
                    [
                        MakeDdmVertex(0f, 0f), MakeDdmVertex(1f, 0f), MakeDdmVertex(0f, 1f), MakeDdmVertex(1f, 1f),
                        MakeDdmVertex(0.25f, 0.25f), MakeDdmVertex(0.75f, 0.25f), MakeDdmVertex(0.25f, 0.75f),
                        MakeDdmVertex(0.75f, 0.75f)
                    ],
                    Indices = [0, 1, 2, 3, 4, 5, 6, 7],
                    Splits = [new DdmSplit(0, 0, 4), new DdmSplit(1, 4, 4)]
                }
            ]
        };
    }

    private static DdmMaterial MakeDdmMaterial(string name, uint drawOrder)
    {
        return new DdmMaterial
        {
            Name = name,
            TextureName = "No_Texture_Map",
            DrawOrder = drawOrder,
            DiffuseR = 255,
            DiffuseG = 255,
            DiffuseB = 255,
            DiffuseA = 255
        };
    }

    private static DdmVertex MakeDdmVertex(float x, float y)
    {
        // Normal (0,0,1) in DDM space maps to +Z in glTF space (-NX,-NY,NZ).
        return new DdmVertex(x, y, 0f, 0f, 0f, 1f, 255, 255, 255, 255, x, y);
    }

    private static PsxMeshFile CreatePsxFile(params PsxMesh[] meshes)
    {
        return new PsxMeshFile
        {
            Version = 4,
            Objects = meshes.Select((_, index) => new PsxMeshObject { MeshIndex = (ushort)index }).ToList(),
            Meshes = meshes.ToList(),
            MeshNameHashes = new uint[meshes.Length],
            TextureHashes = [1, 2, 3],
            ScaleDivisor = 2.25f,
            TranslationDivisor = 2.25f
        };
    }

    private static PsxMesh CreateQuad(float size, float y, uint textureHash, bool semiTransparent = false)
    {
        return CreateShiftedQuad(size, y, textureHash, 0f, semiTransparent);
    }

    private static PsxMesh CreateShiftedQuad(
        float size, float y, uint textureHash, float offsetX, bool semiTransparent = false)
    {
        var half = size * 0.5f;
        return new PsxMesh
        {
            Vertices =
            [
                new PsxVertex { X = offsetX - half, Y = y, Z = -half },
                new PsxVertex { X = offsetX + half, Y = y, Z = -half },
                new PsxVertex { X = offsetX - half, Y = y, Z = half },
                new PsxVertex { X = offsetX + half, Y = y, Z = half }
            ],
            Normals = [new PsxNormal { Y = 1f }],
            Faces =
            [
                new PsxFace
                {
                    IsQuad = true,
                    IsTextured = true,
                    IsSemiTransparent = semiTransparent,
                    TextureHash = textureHash,
                    Index0 = 0,
                    Index1 = 1,
                    Index2 = 2,
                    Index3 = 3
                }
            ]
        };
    }
}

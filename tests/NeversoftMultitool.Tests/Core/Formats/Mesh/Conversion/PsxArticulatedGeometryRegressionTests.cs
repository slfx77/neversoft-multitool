using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.QbKey;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxArticulatedGeometryRegressionTests(TestPaths paths)
{
    private const string BuildName = "Spider-Man (2000-9-1, PSX - Final)";
    private const string PcBuildName = "Spider-Man (2001-8-20, PC - Final)";
    private const string PrototypeBuildName = "Spider-Man (1999-12-15, PSX - Prototype)";
    private static readonly int[] CarnageHandObjects = [13, 14, 17, 18];

    [Fact]
    public void SplineTextureSelection_FollowsMappedHiddenTemplateInsteadOfTextureOrder()
    {
        const uint templateHash = 0x12345678u;
        const uint reorderedDecoyHash = 0x87654321u;
        var templateRead = new PsxFaceReadInfo
        {
            RawFaceIndex = 0,
            Offset = 0,
            Flags = 0x0083,
            Length = 28,
            BytesConsumed = 28,
            UnderreadBytes = 0,
            OverreadBytes = 0,
            IsLengthAligned = true,
            TextureHash = templateHash,
            TextureCoordinates =
            [
                new PsxTextureCoordinate(0, 0),
                new PsxTextureCoordinate(0, 63),
                new PsxTextureCoordinate(63, 0),
                new PsxTextureCoordinate(63, 63)
            ],
            RejectionReason = "invisible (M3dInit STP toggle)"
        };
        var file = new PsxMeshFile
        {
            Version = 0x04,
            Objects = [],
            Meshes =
            [
                new PsxMesh
                {
                    Vertices = [],
                    Normals = [],
                    Faces = [],
                    FaceReadInfos = [templateRead]
                }
            ],
            MeshNameHashes = [],
            // The decoy is deliberately last: the old reverse-slot heuristic
            // selected it even though no hidden template face referenced it.
            TextureHashes = [templateHash, reorderedDecoyHash]
        };
        var squarePng = CreateSolidPng(64, 64);

        Assert.Equal(
            templateHash,
            PsxSplineAppendageGeometry.FindMappedTubeTextureHash(file, 0, _ => squarePng));
    }

    [CorpusFact]
    public void Carnage_FromCdWad_TreatsAxeHandsAsAlternateMeshes()
    {
        using var fixture = OpenArchiveEntry("carnage.psx");
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);

        // The ordinary and axe hands are stitched to the same two wrist
        // joints, but intentionally have different silhouettes/topology.
        // They are pose alternatives, not four simultaneous hands.
        AssertMeshTopology(file, 13, 20, 25);
        AssertMeshTopology(file, 14, 27, 40);
        AssertMeshTopology(file, 17, 20, 25);
        AssertMeshTopology(file, 18, 27, 40);
        Assert.All(CarnageHandObjects, objectIndex =>
        {
            var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(file, objectIndex);
            Assert.Contains(file.Meshes[meshIndex].Vertices,
                static vertex => PsxMeshSemantics.IsExactStitchedReference(vertex.Type));
        });

        Assert.Equal(
            [14, 18],
            PsxMeshSemantics.FindAlternateLeafObjectIndices(file)
                .OrderBy(static index => index)
                .ToArray());

        var document = Parse(fixture.Source, "carnage.psx");
        Assert.Equal(556, document.TriangleCount);

        var handGroups = document.VisibilityGroups
            .Where(static group => group.Source == ModelVisibilityGroupSource.AlternateGeometry)
            .ToArray();
        Assert.Equal(2, handGroups.Length);
        Assert.All(handGroups, static group =>
        {
            Assert.False(group.DefaultEnabled);
            Assert.False(group.IsEnabled);
            Assert.StartsWith("psx.alt.", group.Id, StringComparison.Ordinal);
            Assert.Contains("instead of", group.Label, StringComparison.Ordinal);
            Assert.Null(group.ExclusiveSetId);
        });
        Assert.Contains(handGroups,
            static group => group.SourceReference.Contains("13 / 14", StringComparison.Ordinal));
        Assert.Contains(handGroups,
            static group => group.SourceReference.Contains("17 / 18", StringComparison.Ordinal));

        var axeHandOverrides = handGroups.ToDictionary(
            static group => group.Id,
            static _ => true,
            StringComparer.Ordinal);
        var axeDocument = Parse(fixture.Source, "carnage.psx", axeHandOverrides);
        Assert.Equal(
            handGroups.Select(static group => group.Id),
            axeDocument.VisibilityGroups.Select(static group => group.Id));
        Assert.All(axeDocument.VisibilityGroups, static group => Assert.True(group.IsEnabled));

        var ordinaryHandTriangles = TriangleCount(file, 13) + TriangleCount(file, 17);
        var axeHandTriangles = TriangleCount(file, 14) + TriangleCount(file, 18);
        Assert.Equal(
            document.TriangleCount - ordinaryHandTriangles + axeHandTriangles,
            axeDocument.TriangleCount);
    }

    [CorpusTheory]
    [InlineData("scorpion.psx", 1, 17)]
    [InlineData("docock.psx", 4, 18)]
    [InlineData("superock.psx", 4, 17)]
    public void SplineSupers_FromCdWad_HaveConservativeSevenControllerChains(
        string entryName,
        int expectedChainCount,
        int firstControllerObject)
    {
        using var fixture = OpenArchiveEntry(entryName);
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);

        var chains = PsxSplineAppendageGeometry.DiscoverControllerChains(
            file, fixture.Source, fixture.Source.ReadBytes());

        Assert.Equal(expectedChainCount, chains.Count);
        Assert.Equal(firstControllerObject, chains[0].ObjectIndices[0]);
        Assert.Equal(file.Objects.Count - 1, chains[^1].ObjectIndices[^1]);
        Assert.All(chains, static chain => Assert.Equal(7, chain.ObjectIndices.Count));
        // The tentacle builder fetches the four runs of seven as tentacles 0 to 3 in the order first, third, second,
        // fourth (docock.bin 0x801026F0, superock.bin 0x80111A5C); Scorpion's one run is his tail.
        int[] order = expectedChainCount == 4 ? [0, 2, 1, 3] : [0];
        Assert.Equal(
            order.SelectMany(run => Enumerable.Range(firstControllerObject + 7 * run, 7)),
            chains.SelectMany(static chain => chain.ObjectIndices));
    }

    [CorpusTheory]
    [InlineData(BuildName, "CD.WAD", 16)]
    [InlineData(PcBuildName, "data.pkr", 0)]
    public void ScorpionSplineDiscovery_UsesAnimatedEndpointRelationship_NotMeshChecksum(
        string buildName,
        string archiveName,
        int expectedTipObjectIndex)
    {
        using var fixture = OpenArchiveEntry("scorpion.psx", buildName, archiveName);
        var bytes = fixture.Source.ReadBytes();
        var file = PsxMeshFile.Parse(bytes);
        Assert.NotNull(file);
        Array.Fill(file.MeshNameHashes, 0u);

        var chain = Assert.Single(PsxSplineAppendageGeometry.DiscoverControllerChains(
            file, fixture.Source, bytes));

        Assert.Equal(expectedTipObjectIndex, chain.EmbeddedTipObjectIndex);
        Assert.Equal(
            file.Objects[chain.ObjectIndices[^1]].ParentIndex,
            file.Objects[expectedTipObjectIndex].ParentIndex);
    }

    [CorpusFact]
    public void PrototypeLizardSplineCandidate_HasNoAnimationPairedEndpoint()
    {
        using var fixture = OpenArchiveEntry(
            "lizard.psx", PrototypeBuildName);
        var bytes = fixture.Source.ReadBytes();
        var file = PsxMeshFile.Parse(bytes);
        Assert.NotNull(file);

        Assert.Empty(PsxSplineAppendageGeometry.DiscoverControllerChains(
            file, fixture.Source, bytes));
    }

    [CorpusTheory]
    [InlineData("control.psx")]
    [InlineData("carnage.psx")]
    [InlineData("spidey.psx")]
    public void OrdinaryCharacters_FromCdWad_DoNotMatchSplineControllerSignature(string entryName)
    {
        using var fixture = OpenArchiveEntry(entryName);
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);
        Assert.Empty(PsxSplineAppendageGeometry.FindControllerChains(file));
    }

    [CorpusTheory]
    [InlineData("scorpion.psx", 1, 21)]
    [InlineData("docock.psx", 4, 80)]
    [InlineData("superock.psx", 4, 80)]
    public void SplineSupers_WithDrivingAnimation_BuildTheGamesAppendagesOnAddedJoints(
        string entryName,
        int expectedChainCount,
        int addedJoints)
    {
        using var fixture = OpenArchiveEntry(entryName);
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);
        var chains = PsxSplineAppendageGeometry.DiscoverControllerChains(
            file, fixture.Source, fixture.Source.ReadBytes());
        Assert.Equal(expectedChainCount, chains.Count);

        var document = ParseAnimated(fixture.Source, entryName, file.Objects.Count);

        var skeleton = Assert.Single(document.Skeletons);
        Assert.Equal(file.Objects.Count + addedJoints, skeleton.Bones.Count);
        Assert.NotEmpty(Assert.Single(document.Animations).Channels);

        // The controller boxes only steer the appendage: the game hides them, and the appendage is bound to the joints
        // the import adds after the file's own bones, which follow the boxes in every clip.
        var primitives = document.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        var weightedJoints = primitives
            .Where(static primitive => primitive.Skin != null)
            .SelectMany(static primitive => primitive.Skin!.Influences)
            .SelectMany(PositiveJointIndices)
            .ToHashSet();
        Assert.All(
            chains.SelectMany(static chain => chain.ObjectIndices),
            controllerObject => Assert.DoesNotContain(controllerObject, weightedJoints));

        if (expectedChainCount == 4)
        {
            var clawBytes = fixture.Source.TryReadCompanion("claw.psx");
            Assert.NotNull(clawBytes);
            var claw = PsxMeshFile.Parse(clawBytes);
            Assert.NotNull(claw);
            Assert.Equal([0x00000002u, 0xF65F4E07u, 0x9809FFF5u], claw.TextureHashes);
            var clawMesh = Assert.Single(claw.Meshes);

            // The stream declares 24 records. The last two are opaque records
            // with raw bit 7 set, so the loader's STP XOR deliberately makes
            // them invisible to the ordinary mesh path. They preload the two
            // 64x64 banded runtime spline skins; the 22 drawable claw faces
            // themselves all use slot zero.
            Assert.Equal(24, clawMesh.FaceReadInfos.Count);
            Assert.Equal(22, clawMesh.Faces.Count);
            Assert.Equal([0x0083, 0x0083],
                clawMesh.FaceReadInfos.Skip(22).Select(static info => info.Flags));
            Assert.All(clawMesh.FaceReadInfos.Skip(22), static info =>
            {
                Assert.False(info.IsAccepted);
                Assert.Equal("invisible (M3dInit STP toggle)", info.RejectionReason);
            });
            Assert.All(clawMesh.Faces, static face =>
            {
                Assert.True(face.IsTextured);
                Assert.Equal(0x00000002u, face.TextureHash);
            });
            Assert.Equal(40, clawMesh.Faces.Sum(static face => face.IsQuad ? 2 : 1));

            // Four claw instances of those 40 triangles, with the claw's own 32x32 image and its authored UVs.
            var clawMaterialIndex = MaterialOf(document, 0x00000002u, 32);
            var clawPrimitive = Assert.Single(primitives, primitive => primitive.MaterialIndex == clawMaterialIndex);
            Assert.EndsWith("_claw", clawPrimitive.Name, StringComparison.Ordinal);
            Assert.Equal(expectedChainCount * 40, clawPrimitive.TriangleCount);
            Assert.All(clawPrimitive.Vertices,
                static vertex => Assert.NotEqual(Vector2.Zero, vertex.TexCoord));

            // The ribbons take the checksum the game sets (0x9809FFF5, listed in claw.psx), which the claw locator's
            // structural rule (the claw's mapped hidden template face) also finds.
            var clawTextureProvider = MeshCompanionResolver.BuildPsxTextureProvider(
                fixture.Source, "claw.psx", clawBytes);
            Assert.Equal(
                PsxOckRibbonBuilder.TextureHash,
                PsxSplineAppendageGeometry.FindMappedTubeTextureHash(claw, 0, clawTextureProvider));
            var ribbonMaterialIndex = MaterialOf(document, PsxOckRibbonBuilder.TextureHash, 64);
            var ribbons = primitives
                .Where(static primitive => primitive.NativeMetadata is [PsxSplineRibbonMetadata])
                .ToArray();
            Assert.Equal(expectedChainCount, ribbons.Length);
            Assert.All(ribbons, ribbon =>
            {
                Assert.Equal(ribbonMaterialIndex, ribbon.MaterialIndex);
                Assert.Equal(36, ribbon.TriangleCount);
            });
        }
        else
        {
            // Scorpion's tail uses the image his hook's 28 triangles use; the hook stays an ordinary animated part.
            var tailMaterialIndex = MaterialOf(document, PsxScorpionTailBuilder.TextureHash, 64);
            var tailPrimitive = Assert.Single(primitives,
                static primitive => primitive.NativeMetadata is [PsxScorpionTailMetadata]);
            Assert.Equal(tailMaterialIndex, tailPrimitive.MaterialIndex);
            Assert.Contains(primitives, primitive => primitive.MaterialIndex == tailMaterialIndex &&
                                                     primitive.NativeMetadata.Count == 0 &&
                                                     primitive.TriangleCount == 28);

            // The 88 single-sided faces face out through the clip as the GLB plays it: their geometric normals and the
            // side normals agree. The game culls them by winding (NCLIP on both halves, 0x8007C5EC) and builds every
            // ring as NMT does (X = T x U from GTE OP at 0x801274A0, U = X x T at 0x801274F4). The bind pose is the
            // file's rest, which the game never draws: there the 21 ring joints lie on a straight line along +Z
            // while ring 0 rides the body and ring 22 the hook at their rest placements, so the two end gaps (ring 0
            // to 1 and ring 21 to 22) fold back and 4 of each gap's 8 triangles face in.
            Assert.Equal(176, tailPrimitive.TriangleCount);
            Assert.Equal(168, CountTrianglesWithMatchingNormals(tailPrimitive));

            var (glbBytes, _) = new GltfModelExporter().BuildGlbBytes(document);
            Assert.NotNull(glbBytes);
            using var stream = new MemoryStream(glbBytes, false);
            var model = ModelRoot.ReadGLB(stream);
            var gltfAnimation = Assert.Single(model.LogicalAnimations);
            var matchingAnimatedNormals = new List<int>();
            // The GLB writes the tail and the hook's 28 triangles, which share the material, as one primitive.
            var bindScene = GlbModelLoader.Load(model, null, 0f);
            var bindTail = Assert.Single(
                bindScene.Submeshes,
                static submesh => submesh is { TriangleCount: 204, TextureWidth: 64, TextureHeight: 64 });
            matchingAnimatedNormals.Add(CountTrianglesWithMatchingNormals(bindTail));
            foreach (var amount in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                var time = gltfAnimation.Duration * amount;
                var scene = GlbModelLoader.Load(model, gltfAnimation, time);
                var animatedTail = Assert.Single(
                    scene.Submeshes,
                    static submesh => submesh is { TriangleCount: 204, TextureWidth: 64, TextureHeight: 64 });
                matchingAnimatedNormals.Add(CountTrianglesWithMatchingNormals(animatedTail));
            }

            Assert.Equal([28 + 168, 204, 204, 204, 204, 204], matchingAnimatedNormals);
        }
    }

    [CorpusFact]
    public void PcDocOck_FromDataPkr_AimsEachClawAlongItsLastRibbonChord()
    {
        using var fixture = OpenArchiveEntry(
            "docock.psx", PcBuildName, "data.pkr");
        var fileBytes = fixture.Source.ReadBytes();
        var file = PsxMeshFile.Parse(fileBytes);
        Assert.NotNull(file);
        Assert.Equal((ushort)0x06, file.Version);
        var chains = PsxSplineAppendageGeometry.FindControllerChains(file);
        Assert.Equal(4, chains.Count);
        var rig = PsxSplineAppendageRig.TryCreate(file, chains);
        Assert.NotNull(rig);

        var clawBytes = fixture.Source.TryReadCompanion("claw.psx");
        Assert.NotNull(clawBytes);
        var claw = PsxMeshFile.Parse(clawBytes);
        Assert.NotNull(claw);
        var clawMesh = Assert.Single(claw.Meshes);

        // The archive-authored claw extends 26 units down local -Z from its
        // attachment origin, but only 12 units up +Z. Thus -Z is the distal
        // prong direction, the one the game's angles (0x8005EE54) aim along
        // the chord from sample 17 to sample 18.
        Assert.Equal((short)-26, clawMesh.Vertices.Min(static vertex => vertex.RawZ));
        Assert.Equal((short)12, clawMesh.Vertices.Max(static vertex => vertex.RawZ));

        var document = new ModelDocument { Name = "docock" };
        var textureProvider = MeshCompanionResolver.BuildPsxTextureProvider(
            fixture.Source, "docock.psx", fileBytes);
        var clawTextureProvider = MeshCompanionResolver.BuildPsxTextureProvider(
            fixture.Source, "claw.psx", clawBytes);
        PsxSkinnedGeometryWriter.PopulatePsxSkinned(
            document,
            file,
            null,
            textureProvider,
            false,
            null,
            new PsxSplineClawLocator.ResolvedClaw(
                claw, 0, 0, clawTextureProvider),
            chains,
            null,
            true);

        var clawMaterialIndex = MaterialOf(document, 0x00000002u, 32);
        var clawPrimitive = Assert.Single(
            document.Meshes.SelectMany(static mesh => mesh.Primitives),
            primitive => primitive.MaterialIndex == clawMaterialIndex);
        Assert.Equal(160, clawPrimitive.TriangleCount);
        Assert.NotNull(clawPrimitive.Skin);

        var bones = Assert.Single(document.Skeletons).Bones;
        for (var tentacle = 0; tentacle < PsxSplineAppendageRig.Tentacles; tentacle++)
        {
            var clawJoint = rig.ClawBone(tentacle);
            var center = bones[clawJoint].LocalTransform.Translation;
            var chord = Vector3.Normalize(center - bones[rig.RibbonBone(tentacle, 17)].LocalTransform.Translation);
            var projections = clawPrimitive.Vertices
                .Zip(clawPrimitive.Skin!.Influences)
                .Where(item => item.Second.Joint0 == clawJoint
                               && item.Second.Weight0 > 0f)
                .Select(item => Vector3.Dot(item.First.Position - center, chord))
                .ToArray();

            Assert.NotEmpty(projections);
            Assert.True(projections.Max() > 10f);
            Assert.InRange(projections.Min(), -1e-4f, 1e-4f);
        }
    }

    [CorpusTheory]
    [InlineData("scorpion.psx")]
    [InlineData("docock.psx")]
    [InlineData("superock.psx")]
    public void SplineSupers_WithoutDrivingAnimation_LeaveControllerBoxesUnbound(
        string entryName)
    {
        using var fixture = OpenArchiveEntry(entryName);
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);
        var chains = PsxSplineAppendageGeometry.DiscoverControllerChains(
            file, fixture.Source, fixture.Source.ReadBytes());
        Assert.NotEmpty(chains);

        var document = Parse(fixture.Source, entryName);
        Assert.Empty(document.Animations);
        var weightedJoints = document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .Where(static primitive => primitive.Skin != null)
            .SelectMany(static primitive => primitive.Skin!.Influences)
            .SelectMany(PositiveJointIndices)
            .ToHashSet();

        // The game hides the controller boxes; the appendage built from their stored positions is bound to the
        // added joints, never to the boxes.
        Assert.All(
            chains.SelectMany(static chain => chain.ObjectIndices),
            controllerObject => Assert.DoesNotContain(controllerObject, weightedJoints));
    }

    /// <summary>The material drawing a texture of this checksum and square size.</summary>
    private static int MaterialOf(ModelDocument document, uint checksum, int size)
    {
        var textureIndex = Assert.Single(
                document.Textures.Select((texture, index) => (Texture: texture, Index: index)),
                item => item.Texture.NativeChecksum == checksum
                        && item.Texture.PngBytes is { } bytes
                        && ModelDocumentGeometryAdapter.TryExtractPngDimensions(bytes) == (Width: size, Height: size))
            .Index;
        return Assert.Single(
                document.Materials.Select((material, index) => (Material: material, Index: index)),
                item => item.Material.TextureIndex == textureIndex)
            .Index;
    }

    [CorpusFact]
    public void L8a4_FromCdWad_PreservesButInitiallyHidesKevinWhatIfGeometry()
    {
        using var fixture = OpenArchiveEntry("l8a4_g.psx");
        var file = PsxMeshFile.Parse(fixture.Source.ReadBytes());
        Assert.NotNull(file);
        var ribbon = file.Meshes[47];

        // This is deliberately three long quads in the Kevin_01 What-If
        // alternate. It is not malformed triangle data to cull or triangulate
        // differently, so the raw parse must preserve it even though the
        // companion trigger hides the Kevin_00..05 group by default.
        Assert.Equal(8, ribbon.Vertices.Count);
        Assert.Equal(3, ribbon.Faces.Count);
        Assert.All(ribbon.Faces, static face =>
        {
            Assert.True(face.IsQuad);
            Assert.True(face.IsTextured);
            Assert.Equal((ushort)0x3823, face.Flags);
            Assert.Equal(0x7398654Bu, face.TextureHash);
            Assert.NotNull(face.TextureWibble);
        });

        var longestAuthoredEdge = ribbon.Faces.Max(face =>
            Enumerable.Range(0, 4)
                .Select(slot => Vector3.Distance(
                    Position(ribbon, PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot)),
                    Position(ribbon, PsxGeometryHelpers.GetPsxFaceVertexIndex(face, (slot + 1) % 4))))
                .Max());
        Assert.True(longestAuthoredEdge > 100f);

        Assert.Equal(
            Enumerable.Range(0, 6).Select(index => QbKey.Hash($"Kevin_{index:D2}")),
            file.MeshNameHashes.Skip(46).Take(6));

        var authoredTriangleCount = file.Objects
            .Where(obj => obj.MeshIndex < file.Meshes.Count)
            .Sum(obj => file.Meshes[obj.MeshIndex].Faces.Sum(static face => face.IsQuad ? 2 : 1));
        Assert.Equal(836, authoredTriangleCount);

        var initiallyHidden = PsxTriggerVisibilityResolver.FindInitiallyHiddenMeshes(
            fixture.Source, "l8a4_g.psx", file);
        Assert.All(Enumerable.Range(46, 6),
            meshIndex => Assert.Contains(meshIndex, initiallyHidden));
        var initiallyHiddenTriangles = file.Objects
            .Where(obj => initiallyHidden.Contains(obj.MeshIndex))
            .Sum(obj => file.Meshes[obj.MeshIndex].Faces.Sum(static face => face.IsQuad ? 2 : 1));
        Assert.Equal(384, initiallyHiddenTriangles);

        var objectEntry = fixture.Source.Backend.FindEntry("l8a4_o.psx");
        Assert.NotNull(objectEntry);
        var objectDocument = Parse(
            new ArchiveAssetSource(fixture.Source.Backend, objectEntry),
            "l8a4_o.psx");
        Assert.Equal(766, objectDocument.TriangleCount);

        var document = Parse(fixture.Source, "l8a4_g.psx");
        // With a single unambiguous restart, apply the whole authored default
        // state: Kevin_ plus the A/B/C/D On/Glowing alternates start hidden.
        // Opening the geometry entry also places the level-object bank (stored
        // positions plus PLATFORM re-instances); the bank remains independently
        // openable above as a set of model definitions.
        // Re-pinned 2026-07-23: +316 from the POWERUP layer's items.psx pickups
        // (folded into the placed-object total below).
        // Re-pinned 2026-08-02: the ghost group is DEFAULT-OFF, so bank mesh 17
        // (hash 0x59D3C70F, all faces loader-invisible, placed by PLATFORM node
        // 107) keeps its 40 apparition triangles out of the default total until
        // the toggle is switched on.
        Assert.Equal(2_495, document.TriangleCount);
        const int placedObjectTriangleCount = 2_043;
        Assert.Equal(
            placedObjectTriangleCount,
            document.TriangleCount - (authoredTriangleCount - initiallyHiddenTriangles));
        Assert.DoesNotContain(document.Textures,
            static texture => texture.NativeChecksum == 0x7398654Bu);
        Assert.Contains(document.Textures,
            static texture => texture.NativeChecksum == 0x206C35DAu);

        var kevinGroup = Assert.Single(document.VisibilityGroups,
            static group => group.Source == ModelVisibilityGroupSource.TriggerRange
                            && group.Label.StartsWith("Kevin_00", StringComparison.Ordinal));
        Assert.False(kevinGroup.DefaultEnabled);
        Assert.False(kevinGroup.IsEnabled);
        Assert.StartsWith("psx.trg.", kevinGroup.Id, StringComparison.Ordinal);
        Assert.Contains("SetVisibilityByName", kevinGroup.SourceReference, StringComparison.Ordinal);

        var whatIfDocument = Parse(
            fixture.Source,
            "l8a4_g.psx",
            new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [kevinGroup.Id] = true
            });
        var selectedKevinGroup = Assert.Single(whatIfDocument.VisibilityGroups,
            group => group.Id == kevinGroup.Id);
        Assert.True(selectedKevinGroup.IsEnabled);
        var kevinTriangles = file.Objects
            .Where(static obj => obj.MeshIndex is >= 46 and <= 51)
            .Sum(obj => file.Meshes[obj.MeshIndex].Faces.Sum(static face => face.IsQuad ? 2 : 1));
        Assert.Equal(52, kevinTriangles);
        Assert.Equal(document.TriangleCount + kevinTriangles, whatIfDocument.TriangleCount);
        Assert.Contains(whatIfDocument.Textures,
            static texture => texture.NativeChecksum == 0x7398654Bu);

        var allAuthoredGeometry = Parse(
            fixture.Source,
            "l8a4_g.psx",
            document.VisibilityGroups.ToDictionary(
                static group => group.Id,
                static _ => true,
                StringComparer.Ordinal));
        // Enabling EVERY group also switches on the hidden apparition, which is
        // deliberately excluded from the placed-object subtotal above.
        const int apparitionTriangleCount = 40;
        Assert.Equal(
            authoredTriangleCount + placedObjectTriangleCount + apparitionTriangleCount,
            allAuthoredGeometry.TriangleCount);
    }

    [CorpusFact]
    public void L1a1_FromCdWad_ExposesInitiallyHiddenWhatIfSign()
    {
        using var fixture = OpenArchiveEntry("l1a1_g.psx");
        var document = Parse(fixture.Source, "l1a1_g.psx");
        var signGroup = Assert.Single(document.VisibilityGroups,
            static group => group.Source == ModelVisibilityGroupSource.TriggerRange
                            && group.Label.Contains("NYSign", StringComparison.OrdinalIgnoreCase));
        Assert.False(signGroup.DefaultEnabled);
        Assert.False(signGroup.IsEnabled);

        var enabledDocument = Parse(
            fixture.Source,
            "l1a1_g.psx",
            new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [signGroup.Id] = true
            });
        var enabledSignGroup = Assert.Single(enabledDocument.VisibilityGroups,
            group => group.Id == signGroup.Id);
        Assert.True(enabledSignGroup.IsEnabled);
        Assert.Equal(signGroup.Id, enabledSignGroup.Id);
        Assert.True(enabledDocument.TriangleCount > document.TriangleCount);
    }

    private static IEnumerable<int> PositiveJointIndices(ModelBoneInfluences influences)
    {
        if (influences.Weight0 > 0f)
        {
            yield return influences.Joint0;
        }

        if (influences.Weight1 > 0f)
        {
            yield return influences.Joint1;
        }

        if (influences.Weight2 > 0f)
        {
            yield return influences.Joint2;
        }

        if (influences.Weight3 > 0f)
        {
            yield return influences.Joint3;
        }
    }

    private static int CountTrianglesWithMatchingNormals(ModelPrimitive primitive)
    {
        var matching = 0;
        foreach (var triangle in primitive.Indices.Chunk(3))
        {
            var a = primitive.Vertices[triangle[0]];
            var b = primitive.Vertices[triangle[1]];
            var c = primitive.Vertices[triangle[2]];
            var geometric = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (geometric.LengthSquared() <= 1e-8f)
            {
                continue;
            }

            geometric = Vector3.Normalize(geometric);
            var averageNormal = Vector3.Normalize(a.Normal + b.Normal + c.Normal);
            if (Vector3.Dot(geometric, averageNormal) > 0f)
            {
                matching++;
            }
        }

        return matching;
    }

    private static int CountTrianglesWithMatchingNormals(RenderSubmesh submesh)
    {
        Assert.NotNull(submesh.Normals);
        var matching = 0;
        foreach (var triangle in submesh.Triangles.Chunk(3))
        {
            var a = ReadVector3(submesh.Positions, triangle[0]);
            var b = ReadVector3(submesh.Positions, triangle[1]);
            var c = ReadVector3(submesh.Positions, triangle[2]);
            var geometric = Vector3.Cross(b - a, c - a);
            if (geometric.LengthSquared() <= 1e-8f)
            {
                continue;
            }

            geometric = Vector3.Normalize(geometric);
            var averageNormal = Vector3.Normalize(
                ReadVector3(submesh.Normals!, triangle[0])
                + ReadVector3(submesh.Normals!, triangle[1])
                + ReadVector3(submesh.Normals!, triangle[2]));
            if (Vector3.Dot(geometric, averageNormal) > 0f)
            {
                matching++;
            }
        }

        return matching;
    }

    private static Vector3 ReadVector3(float[] values, int index)
    {
        var offset = index * 3;
        return new Vector3(values[offset], values[offset + 1], values[offset + 2]);
    }

    private static Vector3 Position(PsxMesh mesh, uint vertexIndex)
    {
        var vertex = mesh.Vertices[(int)vertexIndex];
        return new Vector3(vertex.X, vertex.Y, vertex.Z);
    }

    private static void AssertMeshTopology(
        PsxMeshFile file,
        int objectIndex,
        int expectedVertices,
        int expectedFaces)
    {
        var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(file, objectIndex);
        Assert.InRange(meshIndex, 0, file.Meshes.Count - 1);
        Assert.Equal(expectedVertices, file.Meshes[meshIndex].Vertices.Count);
        Assert.Equal(expectedFaces, file.Meshes[meshIndex].Faces.Count);
    }

    private static int TriangleCount(PsxMeshFile file, int objectIndex)
    {
        var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(file, objectIndex);
        return file.Meshes[meshIndex].Faces.Sum(static face => face.IsQuad ? 2 : 1);
    }

    private static byte[] CreateSolidPng(int width, int height)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(128, 128, 128, 255));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static ModelDocument Parse(
        ArchiveAssetSource source,
        string entryName,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = entryName,
            OutputStem = Path.GetFileNameWithoutExtension(entryName),
            SourceKind = ModelSourceKind.Psx,
            VisibilityOverrides = visibilityOverrides
        });
    }

    private static ModelDocument ParseAnimated(
        ArchiveAssetSource source,
        string entryName,
        int boneCount)
    {
        var probe = AnimationDiscovery.FindForCharacter(
                source,
                boneCount,
                TestContext.Current.CancellationToken)
            .First(static item => item is { MatchesSkeleton: true, Source: PsxAnimationSource });
        var animation = Assert.IsType<PsxAnimationSource>(probe.Source).Decode();

        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = entryName,
            OutputStem = Path.GetFileNameWithoutExtension(entryName),
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = new PsxAnimationOptions(Fps: PsxAnimationBank.DefaultPreviewFps),
            PsxAnimationClips = [new PsxAnimationClip("appendage_motion", animation)]
        });
    }

    private ArchiveFixture OpenArchiveEntry(
        string entryName,
        string buildName = BuildName,
        string archiveName = "CD.WAD")
    {
        var archivePath = paths.FindSampleFile(buildName, archiveName);
        Assert.SkipWhen(archivePath == null, $"{buildName} {archiveName} sample not available");
        var backend = ArchiveAssetBackend.TryOpen(archivePath);
        Assert.NotNull(backend);
        try
        {
            var entry = backend.FindEntry(entryName);
            Assert.NotNull(entry);
            return new ArchiveFixture(backend, new ArchiveAssetSource(backend, entry));
        }
        catch
        {
            backend.FileSystem.Dispose();
            throw;
        }
    }

    private sealed class ArchiveFixture(
        ArchiveAssetBackend backend,
        ArchiveAssetSource source) : IDisposable
    {
        internal ArchiveAssetSource Source { get; } = source;

        public void Dispose()
        {
            backend.FileSystem.Dispose();
        }
    }
}
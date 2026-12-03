using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class XbxGeometryWriterSkinTests(TestPaths paths)
{
    private const string Thug2XboxBuild =
        "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";

    private const string ThawPcBuild =
        "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";

    private const string ThawGcBuild =
        "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";

    private const string ThawX360Build =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";

    private const string P8Ps3Build =
        "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";

    private const string NgcBlendInspectionScript = """
                                                    import bpy
                                                    import json
                                                    import sys

                                                    report_path = sys.argv[sys.argv.index('--') + 1]
                                                    scene = bpy.context.scene
                                                    armatures = [obj for obj in scene.objects if obj.type == 'ARMATURE']
                                                    armature = armatures[0] if len(armatures) == 1 else None
                                                    bound_meshes = []
                                                    if armature is not None:
                                                        bound_meshes = [
                                                            obj for obj in scene.objects
                                                            if obj.type == 'MESH' and any(
                                                                modifier.type == 'ARMATURE' and modifier.object == armature
                                                                for modifier in obj.modifiers
                                                            )
                                                        ]

                                                    triangle_count = 0
                                                    for obj in bound_meshes:
                                                        obj.data.calc_loop_triangles()
                                                        triangle_count += len(obj.data.loop_triangles)

                                                    rest_bone_error = 0.0
                                                    if armature is not None:
                                                        for pose_bone in armature.pose.bones:
                                                            rest_bone = armature.data.bones[pose_bone.name]
                                                            rest_bone_error = max(
                                                                rest_bone_error,
                                                                max(
                                                                    abs(pose_bone.matrix[row][column] - rest_bone.matrix_local[row][column])
                                                                    for row in range(4)
                                                                    for column in range(4)
                                                                ),
                                                            )

                                                    scene.frame_set(scene.frame_start)
                                                    bpy.context.view_layer.update()
                                                    depsgraph = bpy.context.evaluated_depsgraph_get()
                                                    rest_vertex_delta = 0.0
                                                    for obj in bound_meshes:
                                                        evaluated = obj.evaluated_get(depsgraph)
                                                        evaluated_mesh = evaluated.to_mesh()
                                                        if len(evaluated_mesh.vertices) != len(obj.data.vertices):
                                                            rest_vertex_delta = float('inf')
                                                        else:
                                                            for index, vertex in enumerate(obj.data.vertices):
                                                                source_world = obj.matrix_world @ vertex.co
                                                                evaluated_world = evaluated.matrix_world @ evaluated_mesh.vertices[index].co
                                                                rest_vertex_delta = max(
                                                                    rest_vertex_delta,
                                                                    (evaluated_world - source_world).length,
                                                                )
                                                        evaluated.to_mesh_clear()

                                                    with open(report_path, 'w', encoding='utf-8') as stream:
                                                        json.dump({
                                                            'Armatures': len(armatures),
                                                            'Bones': len(armature.data.bones) if armature is not None else 0,
                                                            'ArmatureModifiedMeshes': len(bound_meshes),
                                                            'Triangles': triangle_count,
                                                            'RestBoneError': rest_bone_error,
                                                            'RestVertexDelta': rest_vertex_delta,
                                                        }, stream)
                                                    """;

    [Theory]
    [InlineData("Xbox (THUG2)", true)]
    [InlineData("Xbox 360 (Project 8/Proving Ground)", true)]
    [InlineData("PS3 (Project 8/Proving Ground)", true)]
    [InlineData("PC (THAW)", true)]
    [InlineData("GameCube (THAW)", true)]
    [InlineData(XbxSceneFormatPolicy.WiiGxFormat, true)]
    [InlineData("PSP (Project 8)", true)]
    [InlineData("PSP Level (static world; objects omitted)", true)]
    [InlineData("PS2 (THAW)", false)]
    [InlineData("DDM", false)]
    [InlineData(null, false)]
    public void GuiSceneFormatPolicyKeepsEveryScannerLabelOnTheXbxSceneRoute(
        string? format,
        bool expected)
    {
        Assert.Equal(expected, XbxSceneFormatPolicy.IsSceneFormat(format));
    }

    [Theory]
    [InlineData("Xbox (THUG2)", true, false, false, true)]
    [InlineData("PC (THAW)", true, false, false, true)]
    [InlineData("GameCube (THAW)", true, false, false, true)]
    [InlineData("PSP (native GE mesh)", true, false, false, true)]
    [InlineData("PSP (native GE mesh)", false, false, false, false)]
    [InlineData("GameCube (THAW)", false, false, false, false)]
    [InlineData("Xbox 360 (THAW)", true, false, false, false)]
    [InlineData("Xbox 360 (THAW)", true, true, false, true)]
    [InlineData("Xbox 360 (Project 8/Proving Ground)", true, false, true, true)]
    [InlineData("Xbox 360 (Project 8/Proving Ground)", true, false, false, false)]
    [InlineData("PS3 (Project 8/Proving Ground)", true, false, true, false)]
    [InlineData("PS2 (THAW)", true, false, false, false)]
    [InlineData(null, true, false, false, false)]
    public void GuiEligibility_RequiresRetainedSkinRecordsOnAnXbxFamilyScene(
        string? format,
        bool hasSkinnedSectors,
        bool isThawXenSkin,
        bool isLaterXenSkin,
        bool expected)
    {
        Assert.Equal(expected, XbxSkeletonEligibility.Supports(
            format, hasSkinnedSectors, isThawXenSkin, isLaterXenSkin));
    }

    [Fact]
    public void GuiEligibility_KeepsProjectEightPs3InItsOwnExactDomain()
    {
        Assert.True(XbxSkeletonEligibility.Supports(
            "PS3 (Project 8)",
            true,
            isLaterPs3Skin: true));
        Assert.False(XbxSkeletonEligibility.Supports(
            "PS3 (Project 8)",
            true,
            isLaterXenSkin: true));
        Assert.False(XbxSkeletonEligibility.Supports(
            "Xbox 360 (Project 8/Proving Ground)",
            true,
            isLaterPs3Skin: true));
    }

    [Theory]
    [InlineData("chosen.ske", true)]
    [InlineData("CHOSEN.SKE", true)]
    [InlineData(null, false)]
    [InlineData("chosen.ske.ps2", false)]
    [InlineData("chosen.ske.xbx", false)]
    [InlineData("chosen.ske.xen", false)]
    public void PreparedPspRig_RequiresExactPlainSkeProvenance(
        string? sourceName,
        bool expected)
    {
        var skeleton = BuildSkeleton(4);
        var request = new MeshImportRequest
        {
            Source = new FileSystemAssetSource("fixture.skin.psp"),
            FileName = "fixture.skin.psp",
            OutputStem = "fixture",
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = skeleton,
            PreparedSkeletonSourceName = sourceName
        };

        Assert.Equal(
            expected ? skeleton : null,
            MeshModelParser.ResolveCompatiblePreparedMeshSkeleton(
                request,
                XbxMeshSkeletonDomain.Psp));
    }

    [Theory]
    [InlineData(null, false, false, true)]
    [InlineData("legacy.ske", false, false, true)]
    [InlineData("thaw.ske.xen", true, false, false)]
    [InlineData("later.ske.xen", false, false, false)]
    [InlineData("later.ske.ps3", false, false, false)]
    [InlineData("thaw.ske.xen", true, true, true)]
    [InlineData("later.ske.xen", false, true, false)]
    [InlineData("legacy.ske", false, true, false)]
    public void PreparedRigCompatibility_KeepsLegacyAndThawXenMeshDomainsDisjoint(
        string? sourceName,
        bool isExactThawXen,
        bool requireThawXen,
        bool expected)
    {
        // This one guard is consumed by the legacy PS2 writer, both THPS4-PC
        // and PSP composition branches, and the ordinary/Xen Xbx scene route.
        var skeleton = BuildSkeleton(4);
        var request = new MeshImportRequest
        {
            Source = new FileSystemAssetSource("fixture.skin"),
            FileName = "fixture.skin",
            OutputStem = "fixture",
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = skeleton,
            PreparedSkeletonSourceName = sourceName,
            PreparedSkeletonIsExactThawXen = isExactThawXen
        };

        var resolved = MeshModelParser.ResolveCompatiblePreparedMeshSkeleton(
            request, requireThawXen);
        if (expected)
        {
            Assert.Same(skeleton, resolved);
        }
        else
        {
            Assert.Null(resolved);
        }
    }

    [Fact]
    public void GuiControlState_HidesIneligibleAndDisablesAllChangesWhileOwned()
    {
        Assert.Equal(
            new XbxSkeletonControlState(false, false, false),
            XbxSkeletonControlState.Create(
                false,
                true,
                false));
        Assert.Equal(
            new XbxSkeletonControlState(true, true, false),
            XbxSkeletonControlState.Create(
                true,
                false,
                false));
        Assert.Equal(
            new XbxSkeletonControlState(true, true, true),
            XbxSkeletonControlState.Create(
                true,
                true,
                false));
        Assert.Equal(
            new XbxSkeletonControlState(true, false, false),
            XbxSkeletonControlState.Create(
                true,
                true,
                true));
    }

    [Fact]
    public void GuiPreparedSkeletonRequest_CapturesSkeletonAndProvenanceAtomically()
    {
        var skeleton = BuildSkeleton(4);
        var selection = new XbxSkeletonSelection(
            "human.ske.xen",
            skeleton,
            "chars/human.ske.xen",
            true);

        var captured = XbxPreparedSkeletonRequest.Create(
            true,
            selection);

        Assert.Same(skeleton, captured.Skeleton);
        Assert.Equal("chars/human.ske.xen", captured.SourceEntryName);
        Assert.True(captured.IsExactThawXen);
        Assert.False(captured.IsExactLaterXen);
        Assert.False(captured.IsExactLaterPs3);
        Assert.Equal(default, XbxPreparedSkeletonRequest.Create(
            false,
            selection));
        Assert.Equal(default, XbxPreparedSkeletonRequest.Create(
            true,
            null));
    }

    [Fact]
    public void GuiCoordinateScale_AppliesOnlyToWorldzonesInMixedBatch()
    {
        Assert.Equal(2f, MeshGuiCoordinateScalePolicy.Resolve(
            true, 2f));
        Assert.Equal(1f, MeshGuiCoordinateScalePolicy.Resolve(
            false, 2f));
    }

    [Fact]
    public void GuiRenderPolicy_RebuildsEligibleExplicitSkeletonEntries()
    {
        Assert.False(MeshGuiRenderPolicy.IsSkeletonPreviewPending(
            false,
            true,
            true));
        Assert.True(MeshGuiRenderPolicy.IsSkeletonPreviewPending(
            true,
            true,
            true));
        Assert.False(MeshGuiRenderPolicy.RequiresEntryRebuild(
            false,
            false,
            false));
        Assert.True(MeshGuiRenderPolicy.RequiresEntryRebuild(
            false,
            false,
            true));
    }

    [Fact]
    public void RootOnlySkeleton_AllZeroPackedVerticesBindToRootDespiteHasSkinDataFalse()
    {
        var scene = CreateTriangleScene(
            CreateVertex(Vector3.Zero, false),
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false));

        var document = BuildDocument(scene, BuildSkeleton(1));

        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        var skin = Assert.IsType<ModelSkinBinding>(primitive.Skin);
        Assert.Single(document.Skeletons);
        Assert.All(skin.Influences, influence =>
            Assert.Equal(ModelBoneInfluences.Single(0), influence));
    }

    [Fact]
    public void PositiveOutOfRangeJoint_FailsClosedToByteIdenticalRigidOutput()
    {
        var bad = CreateVertex(Vector3.Zero, true, 1, 1f);
        var scene = CreateTriangleScene(
            bad,
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false));

        AssertRigidByteParity(scene, BuildSkeleton(1), 1f);
    }

    [Fact]
    public void ZeroWeightOutOfRangeJoint_DoesNotRejectValidPositiveInfluence()
    {
        var weighted = CreateVertex(
            Vector3.Zero,
            true,
            0,
            2f,
            999);
        var scene = CreateTriangleScene(
            weighted,
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false));

        var document = BuildDocument(scene, BuildSkeleton(1));

        var skin = Assert.IsType<ModelSkinBinding>(
            Assert.Single(Assert.Single(document.Meshes).Primitives).Skin);
        Assert.Equal(1f, skin.Influences[0].Weight0);
        Assert.Equal(0, skin.Influences[0].Joint3);
        Assert.Equal(0f, skin.Influences[0].Weight3);
    }

    [Fact]
    public void SubnormalPositiveWeight_NormalizesWithoutOverflow()
    {
        var weighted = CreateVertex(
            Vector3.Zero,
            true,
            weight0: float.Epsilon);
        var scene = CreateTriangleScene(
            weighted,
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false));

        var document = BuildDocument(scene, BuildSkeleton(1));

        var skin = Assert.IsType<ModelSkinBinding>(
            Assert.Single(Assert.Single(document.Meshes).Primitives).Skin);
        Assert.True(float.IsFinite(skin.Influences[0].Weight0));
        Assert.Equal(1f, skin.Influences[0].Weight0);
    }

    [Fact]
    public void InvalidUnreferencedVertex_DoesNotRejectEmittedSkin()
    {
        var vertices = new[]
        {
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false),
            CreateVertex(Vector3.One, true, 99, 1f)
        };
        var scene = CreateScene(CreateSector(vertices, [0, 1, 2], true));

        var document = BuildDocument(scene, BuildSkeleton(1));

        Assert.Single(document.Skeletons);
        Assert.NotNull(Assert.Single(Assert.Single(document.Meshes).Primitives).Skin);
    }

    [Theory]
    [InlineData(XbxNativeSkinProfile.LaterXen)]
    [InlineData(XbxNativeSkinProfile.LaterPs3)]
    [InlineData(XbxNativeSkinProfile.Psp)]
    public void LaterNativeSkin_PreflightsUnreferencedPositiveInfluencesBeforeAnyEmission(
        XbxNativeSkinProfile profile)
    {
        var vertices = new[]
        {
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, true, weight0: 1f),
            CreateVertex(Vector3.UnitY, true, weight0: 1f),
            CreateVertex(Vector3.One, true, 4, 1f)
        };
        var sector = CreateSector(vertices, [0, 1, 2], true);
        var scene = new ParsedXbxScene
        {
            Materials = [],
            Links = [],
            Sectors = [sector],
            NativeSkinProfile = profile
        };

        AssertRigidByteParity(scene, BuildSkeleton(4), 1f);
    }

    [Theory]
    [InlineData((int)XbxMeshSkeletonDomain.Legacy, "legacy.ske", false, false, false, true)]
    [InlineData((int)XbxMeshSkeletonDomain.Legacy, "later.ske.xen", false, true, false, false)]
    [InlineData((int)XbxMeshSkeletonDomain.ThawXen, "thaw.ske.xen", true, false, false, true)]
    [InlineData((int)XbxMeshSkeletonDomain.ThawXen, "later.ske.xen", false, true, false, false)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterXen, "later.ske.xen", false, true, false, true)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterXen, "thaw.ske.xen", true, false, false, false)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterXen, "later.ske.ps3", false, true, false, false)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterPs3, "later.ske.ps3", false, false, true, true)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterPs3, "later.ske.xen", false, true, false, false)]
    [InlineData((int)XbxMeshSkeletonDomain.LaterPs3, "thaw.ske.xen", true, false, false, false)]
    public void PreparedRigCompatibility_KeepsLaterPlatformDomainsDistinct(
        int domainValue,
        string sourceName,
        bool exactThaw,
        bool exactLater,
        bool exactLaterPs3,
        bool expected)
    {
        var skeleton = BuildSkeleton(4);
        var request = new MeshImportRequest
        {
            Source = new FileSystemAssetSource("fixture.skin"),
            FileName = "fixture.skin",
            OutputStem = "fixture",
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = skeleton,
            PreparedSkeletonSourceName = sourceName,
            PreparedSkeletonIsExactThawXen = exactThaw,
            PreparedSkeletonIsExactLaterXen = exactLater,
            PreparedSkeletonIsExactLaterPs3 = exactLaterPs3
        };

        var domain = (XbxMeshSkeletonDomain)domainValue;
        var resolved = MeshModelParser.ResolveCompatiblePreparedMeshSkeleton(request, domain);
        Assert.Equal(expected, ReferenceEquals(skeleton, resolved));
    }

    [Fact]
    public void InvalidDiscardedDegenerateTriangle_DoesNotBlockValidTriangle()
    {
        var vertices = new[]
        {
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false),
            CreateVertex(Vector3.One, true, 99, 1f)
        };
        var scene = CreateScene(CreateSector(
            vertices,
            [0, 1, 2, 0, 0, 3],
            true));

        var document = BuildDocument(scene, BuildSkeleton(1));

        Assert.Single(document.Skeletons);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        Assert.NotNull(primitive.Skin);
        Assert.Equal(3, primitive.Vertices.Length);
    }

    [Fact]
    public void FivePositiveLanesOnGeometricallyDegenerateTriangle_AreNotConstructed()
    {
        var discarded = CreateVertex(new Vector3(4f, 0f, 0f), true, weight0: 0.2f);
        discarded.BoneIndex1 = 1;
        discarded.BoneIndex2 = 2;
        discarded.BoneIndex3 = 3;
        discarded.BoneIndex4 = 4;
        discarded.BoneWeight1 = 0.2f;
        discarded.BoneWeight2 = 0.2f;
        discarded.BoneWeight3 = 0.2f;
        discarded.BoneWeight4 = 0.2f;
        var vertices = new[]
        {
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, true, weight0: 1f),
            CreateVertex(Vector3.UnitY, true, weight0: 1f),
            CreateVertex(new Vector3(2f, 0f, 0f), false),
            CreateVertex(new Vector3(3f, 0f, 0f), false),
            discarded
        };
        var scene = CreateScene(CreateSector(
            vertices,
            [0, 1, 2, 3, 4, 5],
            true));

        var document = BuildDocument(scene, BuildSkeleton(5));

        Assert.Single(document.Skeletons);
        Assert.Equal(1, document.TriangleCount);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        var skin = Assert.IsType<ModelSkinBinding>(primitive.Skin);
        Assert.Equal(3, skin.Influences.Length);
    }

    [Fact]
    public void NonUnitCoordinateScale_PreservesByteIdenticalRigidOutput()
    {
        var scene = CreateTriangleScene(
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, true, weight0: 1f),
            CreateVertex(Vector3.UnitY, true, weight0: 1f));

        AssertRigidByteParity(scene, BuildSkeleton(1), 2f);
    }

    [Fact]
    public void MalformedInfluence_FailsClosedWithoutOrphanSkeletonOrSkin()
    {
        var malformed = CreateVertex(Vector3.Zero, true, weight0: float.NaN);
        var scene = CreateTriangleScene(
            malformed,
            CreateVertex(Vector3.UnitX, false),
            CreateVertex(Vector3.UnitY, false));

        var document = BuildDocument(scene, BuildSkeleton(1));

        Assert.Empty(document.Skeletons);
        Assert.All(document.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));
    }

    [Fact]
    public void SectorFlagAndEmittedTriangleAreBothRequiredForSkinEmission()
    {
        var scene = CreateTriangleScene(
            CreateVertex(Vector3.Zero, true, weight0: 1f),
            CreateVertex(Vector3.UnitX, true, weight0: 1f),
            CreateVertex(Vector3.UnitY, true, weight0: 1f),
            false);

        var document = BuildDocument(scene, BuildSkeleton(1));

        Assert.Empty(document.Skeletons);
        Assert.Null(Assert.Single(Assert.Single(document.Meshes).Primitives).Skin);
    }

    [Fact]
    public void MalformedUnskinnedSector_DoesNotBlockValidSkinnedSector()
    {
        var valid = CreateSector(
            [
                CreateVertex(Vector3.Zero, true, weight0: 1f),
                CreateVertex(Vector3.UnitX, false),
                CreateVertex(Vector3.UnitY, false)
            ],
            [0, 1, 2],
            true,
            1);
        var malformedRigid = CreateSector(
            [
                CreateVertex(Vector3.Zero, true, 99, 1f),
                CreateVertex(Vector3.UnitX, false),
                CreateVertex(Vector3.UnitY, false)
            ],
            [0, 1, 2],
            false,
            2);

        var document = BuildDocument(CreateScene(valid, malformedRigid), BuildSkeleton(1));

        Assert.Single(document.Skeletons);
        var primitives = document.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Single(primitives, primitive => primitive.Skin != null);
        Assert.Single(primitives, primitive => primitive.Skin == null);
    }

    [Fact]
    public void InvalidReferencedSkinnedSector_RejectsSkinGloballyWithoutOrphan()
    {
        var valid = CreateSector(
            [
                CreateVertex(Vector3.Zero, true, weight0: 1f),
                CreateVertex(Vector3.UnitX, false),
                CreateVertex(Vector3.UnitY, false)
            ],
            [0, 1, 2],
            true,
            1);
        var invalid = CreateSector(
            [
                CreateVertex(Vector3.Zero, true, 1, 1f),
                CreateVertex(Vector3.UnitX, false),
                CreateVertex(Vector3.UnitY, false)
            ],
            [0, 1, 2],
            true,
            2);

        var scene = CreateScene(valid, invalid);
        var document = BuildDocument(scene, BuildSkeleton(1));

        Assert.Empty(document.Skeletons);
        Assert.All(document.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));
        AssertRigidByteParity(scene, BuildSkeleton(1), 1f);
    }

    [CorpusFact]
    public void RealAnlPigeon_ExplicitExactSkeletonEmitsFourJointSkinAndRestPoseIdentity()
    {
        var skinPath = paths.FindSampleFile(Thug2XboxBuild, "Anl_Pigeon.skin.xbx");
        var skeletonPath = paths.FindSampleFile(Thug2XboxBuild, "anl_pigeon.ske.xbx");
        Assert.SkipWhen(skinPath == null || skeletonPath == null,
            "THUG2 Xbox pigeon skin/skeleton fixtures are unavailable");

        var parsed = XbxSceneFile.Parse(skinPath);
        Assert.Equal(46, parsed.TotalVertices);
        Assert.Equal(45, parsed.TotalTriangles);

        var rigid = ParseReal(skinPath, null);
        Assert.Empty(rigid.Skeletons);
        Assert.All(rigid.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));

        var skinned = ParseReal(skinPath, skeletonPath);
        var skeleton = Assert.Single(skinned.Skeletons);
        Assert.Equal(4, skeleton.Bones.Count);
        Assert.Equal(45, skinned.TriangleCount);
        Assert.Single(
            skinned.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => primitive.Skin != null);
        AssertRestPoseIdentity(skinned, skeleton);

        var (glbBytes, triangles) = new GltfModelExporter().BuildGlbBytes(skinned);
        Assert.Equal(45, triangles);
        var glb = ModelRoot.ReadGLB(new MemoryStream(glbBytes!));
        Assert.Equal(4, Assert.Single(glb.LogicalSkins).JointsCount);
        Assert.Equal(46, glb.LogicalMeshes
            .SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetVertexAccessor("POSITION").Count));

        var directorySelected = ParseReal(skinPath, Path.GetDirectoryName(skeletonPath)!);
        Assert.Equal(4, Assert.Single(directorySelected.Skeletons).Bones.Count);

        var preparedSkeleton = SkeletonAssetLoader.Parse(
            Path.GetFileName(skeletonPath), File.ReadAllBytes(skeletonPath));
        var prepared = ParseReal(
            skinPath, null, preparedSkeleton);
        Assert.Equal(4, Assert.Single(prepared.Skeletons).Bones.Count);
    }

    [CorpusFact]
    public void RealThawXenPigeon_PreparedRigRequiresExactSourceProvenance()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2ped.pak",
            "models", "animals", "anl_pigeon", "anl_pigeon.skin.skin.xen");
        var skeletonPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2.pak",
            "anl_pigeon.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(skeletonPath),
            "THAW Xbox 360 pigeon skin/skeleton fixtures are unavailable");

        var skeleton = SkeletonAssetLoader.Parse(
            Path.GetFileName(skeletonPath), File.ReadAllBytes(skeletonPath));
        var rigid = ParseReal(skinPath, null);
        var authorized = ParseReal(
            skinPath,
            null,
            skeleton,
            Path.GetFileName(skeletonPath),
            true);

        Assert.Equal(45, authorized.TriangleCount);
        Assert.Equal(4, Assert.Single(authorized.Skeletons).Bones.Count);
        Assert.Single(authorized.Meshes.SelectMany(static mesh => mesh.Primitives),
            static primitive => primitive.Skin != null);

        var rigidBytes = new GltfModelExporter().BuildGlbBytes(rigid).GlbBytes;
        foreach (var rejected in new[]
                 {
                     ParseReal(skinPath, null, skeleton),
                     ParseReal(skinPath, null, skeleton, "later.ske.xen"),
                     ParseReal(skinPath, null, skeleton, "legacy.ske.xbx"),
                     ParseReal(skinPath, null, skeleton, "rig.ske.ps3", true)
                 })
        {
            Assert.Empty(rejected.Skeletons);
            Assert.Equal(
                rigidBytes,
                new GltfModelExporter().BuildGlbBytes(rejected).GlbBytes);
        }
    }

    [CorpusFact]
    public void RealThawWpcPigeon_WithExplicitGcPigeonSkeletonEmitsSkin()
    {
        var skinPath = paths.FindSampleFile(ThawPcBuild, "anl_pigeon.skin.wpc");
        var skeletonPath = paths.FindSampleFile(ThawGcBuild, "anl_pigeon.ske.ngc");
        Assert.SkipWhen(skinPath == null || skeletonPath == null,
            "THAW PC pigeon and GC pigeon skeleton fixtures are unavailable");

        var parsed = ThawSceneFile.Parse(File.ReadAllBytes(skinPath));
        Assert.Equal(46, parsed.TotalVertices);
        Assert.Equal(45, parsed.TotalTriangles);

        var rigid = ParseReal(skinPath, null);
        Assert.Empty(rigid.Skeletons);
        Assert.All(rigid.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));

        var document = ParseReal(skinPath, skeletonPath);

        Assert.Equal(45, document.TriangleCount);
        Assert.Equal(4, Assert.Single(document.Skeletons).Bones.Count);
        Assert.Single(
            document.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => primitive.Skin != null);
        AssertRestPoseIdentity(document, Assert.Single(document.Skeletons));

        var (glbBytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(45, triangles);
        var glb = ModelRoot.ReadGLB(new MemoryStream(glbBytes!));
        Assert.Equal(4, Assert.Single(glb.LogicalSkins).JointsCount);
        Assert.Equal(46, glb.LogicalMeshes
            .SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetVertexAccessor("POSITION").Count));
    }

    [CorpusFact]
    public void RealThawNgcPigeon_PreparedRigMatchesDirectCliRigExactly()
    {
        var skinPath = paths.FindSampleFile(ThawGcBuild, "anl_pigeon.skin.ngc");
        var skeletonPath = paths.FindSampleFile(ThawGcBuild, "anl_pigeon.ske.ngc");
        Assert.SkipWhen(skinPath == null || skeletonPath == null,
            "THAW GameCube pigeon skin/skeleton fixtures are unavailable");

        var parsed = NgcSceneFile.Parse(File.ReadAllBytes(skinPath));
        Assert.Equal(46, parsed.TotalVertices);
        Assert.Equal(45, parsed.TotalTriangles);
        Assert.Contains(parsed.Sectors, static sector => sector.IsSkinned);

        var rigid = ParseReal(skinPath, null);
        Assert.Empty(rigid.Skeletons);
        Assert.All(rigid.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));

        var direct = ParseReal(skinPath, skeletonPath);
        var preparedSkeleton = SkeletonAssetLoader.Parse(
            Path.GetFileName(skeletonPath), File.ReadAllBytes(skeletonPath));
        var prepared = ParseReal(
            skinPath, null, preparedSkeleton);

        Assert.Equal(45, prepared.TriangleCount);
        var skeleton = Assert.Single(prepared.Skeletons);
        Assert.Equal(4, skeleton.Bones.Count);
        Assert.Single(
            prepared.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => primitive.Skin != null);
        AssertRestPoseIdentity(prepared, skeleton);

        var (directGlb, directTriangles) = new GltfModelExporter().BuildGlbBytes(direct);
        var (preparedGlb, preparedTriangles) = new GltfModelExporter().BuildGlbBytes(prepared);
        Assert.Equal(45, directTriangles);
        Assert.Equal(directTriangles, preparedTriangles);
        Assert.Equal(directGlb, preparedGlb);

        var glb = ModelRoot.ReadGLB(new MemoryStream(preparedGlb!));
        Assert.Equal(4, Assert.Single(glb.LogicalSkins).JointsCount);
        Assert.Equal(46, glb.LogicalMeshes
            .SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetVertexAccessor("POSITION").Count));
    }

    [CorpusFact]
    public void RealProjectEightPs3Pigeon_ExplicitExactRigEmitsNativeSkin()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, P8Ps3Build, "PS3_GAME", "USRDIR", "DATA");
        var skinPath = Path.Combine(root, "MODELS", "ANIMALS", "anl_pigeon.skin.ps3");
        var skeletonPath = Path.Combine(root, "ZONES", "global.pak", "anl_pigeon.ske.ps3");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(skeletonPath),
            "Project 8 PS3 pigeon skin/VRAM/rig fixtures are unavailable");

        var rigid = ParseReal(skinPath, null);
        var direct = ParseReal(skinPath, skeletonPath);
        Assert.Empty(rigid.Skeletons);
        var skeleton = Assert.Single(direct.Skeletons);
        Assert.Equal(8, skeleton.Bones.Count);
        Assert.Equal(334, direct.TriangleCount);
        Assert.Equal(rigid.TriangleCount, direct.TriangleCount);
        Assert.All(direct.Meshes.SelectMany(static mesh => mesh.Primitives),
            static primitive =>
            {
                Assert.NotNull(primitive.Skin);
                Assert.Equal(primitive.Vertices.Length, primitive.Skin!.Influences.Length);
            });
        AssertRestPoseIdentity(direct, skeleton);

        var parsedSkeleton = SkeletonAssetLoader.Parse(
            Path.GetFileName(skeletonPath), File.ReadAllBytes(skeletonPath));
        var prepared = ParseReal(
            skinPath,
            null,
            parsedSkeleton,
            Path.GetFileName(skeletonPath),
            preparedSkeletonIsExactLaterPs3: true);
        var rejectedXenProvenance = ParseReal(
            skinPath,
            null,
            parsedSkeleton,
            "anl_pigeon.ske.xen",
            preparedSkeletonIsExactLaterXen: true);

        var exporter = new GltfModelExporter();
        Assert.Equal(
            exporter.BuildGlbBytes(direct).GlbBytes,
            exporter.BuildGlbBytes(prepared).GlbBytes);
        Assert.Equal(
            exporter.BuildGlbBytes(rigid).GlbBytes,
            exporter.BuildGlbBytes(rejectedXenProvenance).GlbBytes);
    }

    [CorpusFact]
    public void RealThawNgcPigeon_PreparedRigBlendHasRestBoundFourBoneArmature()
    {
        var helperPath = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importerPath = Path.Combine(
            AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        if (string.IsNullOrWhiteSpace(helperPath)
            || !File.Exists(helperPath)
            || !File.Exists(importerPath))
        {
            Assert.Skip(
                "Set NEVERSOFT_BLENDER_HELPER to Blender 5.1 and ensure " +
                "BlenderExporter/import_package.py is copied to run this GameCube Blend oracle.");
        }

        var skinPath = paths.FindSampleFile(ThawGcBuild, "anl_pigeon.skin.ngc");
        var skeletonPath = paths.FindSampleFile(ThawGcBuild, "anl_pigeon.ske.ngc");
        Assert.SkipWhen(skinPath == null || skeletonPath == null,
            "THAW GameCube pigeon skin/skeleton fixtures are unavailable");

        var preparedSkeleton = SkeletonAssetLoader.Parse(
            Path.GetFileName(skeletonPath), File.ReadAllBytes(skeletonPath));
        var document = ParseReal(
            skinPath, null, preparedSkeleton);

        using var temp = new BlendTempDirectory();
        var result = ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = temp.Path,
            OutputStem = "anl_pigeon_gc",
            Format = MeshOutputFormat.Blend,
            BlenderHelperPath = helperPath,
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.Equal(45, result.Triangles);
        var blendPath = Assert.Single(result.OutputPaths);
        Assert.True(File.Exists(blendPath));

        var report = InspectNgcBlend(helperPath, blendPath, temp.Path);
        Assert.Equal(1, report.Armatures);
        Assert.Equal(4, report.Bones);
        Assert.Equal(1, report.ArmatureModifiedMeshes);
        Assert.Equal(45, report.Triangles);
        Assert.InRange(report.RestBoneError, 0f, 1e-5f);
        Assert.InRange(report.RestVertexDelta, 0f, 1e-5f);
    }

    private static NgcBlendReport InspectNgcBlend(
        string helperPath,
        string blendPath,
        string tempDirectory)
    {
        var inspectScript = Path.Combine(tempDirectory, "inspect_ngc_skin.py");
        var reportPath = Path.Combine(tempDirectory, "ngc_skin_report.json");
        File.WriteAllText(inspectScript, NgcBlendInspectionScript);

        using var process = new Process();
        process.StartInfo.FileName = helperPath;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.ArgumentList.Add("--background");
        process.StartInfo.ArgumentList.Add(blendPath);
        process.StartInfo.ArgumentList.Add("--python-exit-code");
        process.StartInfo.ArgumentList.Add("1");
        process.StartInfo.ArgumentList.Add("--python");
        process.StartInfo.ArgumentList.Add(inspectScript);
        process.StartInfo.ArgumentList.Add("--");
        process.StartInfo.ArgumentList.Add(reportPath);

        Assert.True(process.Start(), "Failed to start Blender for GameCube skin inspection.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && File.Exists(reportPath),
            $"Blender GameCube skin inspection failed ({process.ExitCode})." +
            Environment.NewLine + stdout + Environment.NewLine + stderr);
        return JsonSerializer.Deserialize<NgcBlendReport>(File.ReadAllText(reportPath))!;
    }

    private static ModelDocument ParseReal(
        string skinPath,
        string? skeletonPath,
        Ps2Skeleton? preparedSkeleton = null,
        string? preparedSkeletonSourceName = null,
        bool preparedSkeletonIsExactThawXen = false,
        bool preparedSkeletonIsExactLaterXen = false,
        bool preparedSkeletonIsExactLaterPs3 = false)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skinPath),
            FileName = Path.GetFileName(skinPath),
            OutputStem = "Anl_Pigeon",
            SourceKind = ModelSourceKind.XbxScene,
            SkeletonPath = skeletonPath,
            PreparedSkeleton = preparedSkeleton,
            PreparedSkeletonSourceName = preparedSkeletonSourceName,
            PreparedSkeletonIsExactThawXen = preparedSkeletonIsExactThawXen,
            PreparedSkeletonIsExactLaterXen = preparedSkeletonIsExactLaterXen,
            PreparedSkeletonIsExactLaterPs3 = preparedSkeletonIsExactLaterPs3
        });
    }

    private static ModelDocument BuildDocument(
        ParsedXbxScene scene,
        Ps2Skeleton? skeleton,
        float coordinateScale = 1f)
    {
        var document = new ModelDocument { Name = "xbx_skin", SourceKind = ModelSourceKind.XbxScene };
        XbxGeometryWriter.PopulateXbxScene(
            document, scene, null, coordinateScale, skeleton);
        return document;
    }

    private static void AssertRigidByteParity(
        ParsedXbxScene scene,
        Ps2Skeleton skeleton,
        float coordinateScale)
    {
        var expected = BuildDocument(scene, null, coordinateScale);
        var actual = BuildDocument(scene, skeleton, coordinateScale);
        Assert.Empty(actual.Skeletons);
        Assert.All(actual.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => Assert.Null(primitive.Skin));

        var expectedBytes = new GltfModelExporter().BuildGlbBytes(expected).GlbBytes;
        var actualBytes = new GltfModelExporter().BuildGlbBytes(actual).GlbBytes;
        Assert.Equal(expectedBytes, actualBytes);
    }

    private static ParsedXbxScene CreateTriangleScene(
        XbxVertex v0,
        XbxVertex v1,
        XbxVertex v2,
        bool isSkinnedSector = true)
    {
        return CreateScene(CreateSector(
            [v0, v1, v2],
            [0, 1, 2],
            isSkinnedSector));
    }

    private static ParsedXbxScene CreateScene(params XbxSector[] sectors)
    {
        return new ParsedXbxScene
        {
            Materials = [],
            Links = [],
            Sectors = sectors
        };
    }

    private static XbxSector CreateSector(
        XbxVertex[] vertices,
        ushort[] faceIndices,
        bool isSkinned,
        uint checksum = 0x1234u)
    {
        return new XbxSector
        {
            Checksum = checksum,
            Flags = isSkinned ? 0x10 : 0,
            Meshes =
            [
                new XbxMesh
                {
                    MaterialChecksum = 0x5678u,
                    Vertices = vertices,
                    FaceIndices = faceIndices,
                    IsPreTriangulated = true
                }
            ]
        };
    }

    private static XbxVertex CreateVertex(
        Vector3 position,
        bool hasSkinData,
        int joint0 = 0,
        float weight0 = 0f,
        int joint3 = 0,
        float weight3 = 0f)
    {
        return new XbxVertex
        {
            Position = position,
            Normal = Vector3.UnitZ,
            Color = Vector4.One,
            HasNormal = true,
            HasColor = true,
            HasSkinData = hasSkinData,
            BoneIndex0 = joint0,
            BoneIndex3 = joint3,
            BoneWeight0 = weight0,
            BoneWeight3 = weight3
        };
    }

    private static Ps2Skeleton BuildSkeleton(int count)
    {
        var bones = new Ps2Bone[count];
        for (var index = 0; index < count; index++)
        {
            bones[index] = new Ps2Bone
            {
                NameChecksum = 0x100u + (uint)index,
                ParentChecksum = index == 0 ? 0 : 0x100u + (uint)(index - 1),
                FlipChecksum = 0x100u + (uint)index,
                ParentIndex = index - 1,
                LocalRotation = Quaternion.Identity,
                LocalTranslation = index == 0 ? Vector3.Zero : Vector3.UnitY,
                InverseBindMatrix = Matrix4x4.CreateTranslation(0f, -index, 0f)
            };
        }

        return new Ps2Skeleton { Version = 2, Flags = 0, Bones = bones };
    }

    private static void AssertRestPoseIdentity(ModelDocument document, ModelSkeleton skeleton)
    {
        var world = new Matrix4x4[skeleton.Bones.Count];
        for (var index = 0; index < skeleton.Bones.Count; index++)
        {
            var bone = skeleton.Bones[index];
            world[index] = bone.ParentIndex < 0
                ? bone.LocalTransform
                : bone.LocalTransform * world[bone.ParentIndex];
            AssertMatrixClose(Matrix4x4.Identity, bone.InverseBindMatrix * world[index]);
        }

        foreach (var primitive in document.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            if (primitive.Skin is not { } skin)
            {
                continue;
            }

            for (var index = 0; index < primitive.Vertices.Length; index++)
            {
                var source = primitive.Vertices[index].Position;
                var influence = skin.Influences[index];
                var restored = Vector3.Zero;
                AddWeighted(ref restored, source, influence.Joint0, influence.Weight0, skeleton, world);
                AddWeighted(ref restored, source, influence.Joint1, influence.Weight1, skeleton, world);
                AddWeighted(ref restored, source, influence.Joint2, influence.Weight2, skeleton, world);
                AddWeighted(ref restored, source, influence.Joint3, influence.Weight3, skeleton, world);
                AssertVectorClose(source, restored);
            }
        }
    }

    private static void AddWeighted(
        ref Vector3 result,
        Vector3 source,
        int joint,
        float weight,
        ModelSkeleton skeleton,
        Matrix4x4[] world)
    {
        if (weight <= 0f)
        {
            return;
        }

        result += Vector3.Transform(
            source, skeleton.Bones[joint].InverseBindMatrix * world[joint]) * weight;
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        var expectedValues = new[]
        {
            expected.M11, expected.M12, expected.M13, expected.M14,
            expected.M21, expected.M22, expected.M23, expected.M24,
            expected.M31, expected.M32, expected.M33, expected.M34,
            expected.M41, expected.M42, expected.M43, expected.M44
        };
        var actualValues = new[]
        {
            actual.M11, actual.M12, actual.M13, actual.M14,
            actual.M21, actual.M22, actual.M23, actual.M24,
            actual.M31, actual.M32, actual.M33, actual.M34,
            actual.M41, actual.M42, actual.M43, actual.M44
        };
        for (var index = 0; index < expectedValues.Length; index++)
        {
            Assert.InRange(MathF.Abs(expectedValues[index] - actualValues[index]), 0f, 1e-4f);
        }
    }

    private static void AssertVectorClose(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(MathF.Abs(expected.X - actual.X), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(expected.Y - actual.Y), 0f, 1e-4f);
        Assert.InRange(MathF.Abs(expected.Z - actual.Z), 0f, 1e-4f);
    }

    private sealed record NgcBlendReport(
        int Armatures,
        int Bones,
        int ArmatureModifiedMeshes,
        int Triangles,
        float RestBoneError,
        float RestVertexDelta);

    private sealed class BlendTempDirectory : IDisposable
    {
        public BlendTempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-ngc-skin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch
            {
                // Blender can briefly retain a file handle during process teardown.
            }
        }
    }
}

using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.Core.Presentation;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises the actual selected-file import route with independently encoded custom material and raw raster inputs.</summary>
public sealed class DffPs2SkinNativePreviewTests(TestPaths paths)
{
    private const string Identity = "original.pre::models/selected.skn#3";
    private static readonly string[] ExpectedReads = ["primary", "sample"];
    private static readonly int[] ReversedCorners = [1, 0, 2];

    /// <summary>Imports the hash-pinned original skin and its actual loose companion through the production entry point.</summary>
    [Fact]
    public void OriginalSelectedSkaterPreparesEveryAuthoredMaterialAndTriangle()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The retained original THPS3 build is unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)"),
            "SKATE3/pre/cas_male/models/skater_m/skater_m.skn");
        Assert.SkipWhen(!File.Exists(file) || !File.Exists(Path.ChangeExtension(file, ".tex")), "The original skin/texture pair is unavailable.");
        Assert.Equal("DB56BFBC17E0772E7B3C1DD03D9C0CE5863A2723C714525B325F6533779F99B6",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
        Assert.Equal("A93A6F8A63D7D15CB2346959880627BF30F011CDA275D6D007E60856B0927989",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.ChangeExtension(file, ".tex")))));
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(file),
            FileName = Path.GetFileName(file),
            OutputStem = "selected",
            SourceKind = ModelSourceKind.RenderWareDff,
            CancellationToken = token
        });
        var original = ((RenderWareDffNativeSource)document.NativeSource!).Clump;
        Assert.Null(original.NativePreviewUnsupportedReason);
        Assert.Equal(2, original.Atomics.Length);
        Assert.True(original.FreshPs2Metadata!.HasInactiveFrameCatalog);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, file, out var scene, out var reason, token), reason);
        Assert.Equal(11, scene.Materials.Count);
        Assert.Equal(11, Assert.Single(scene.Meshes).Primitives.Count);
        Assert.Equal(2536 * 3, scene.Meshes[0].Primitives.Sum(static primitive => primitive.Indices.Count));
        Assert.Equal(29, Assert.Single(scene.Skins).JointNodeIndices.Count);
        Assert.Empty(scene.Animations); // A fresh read never activates stored default controllers.
        Assert.True(DffPs2SkinSceneAdapter.CanCaptureRestThumbnail(scene));
        Assert.False(DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene));
        Assert.NotEmpty(scene.Images);
    }

    /// <summary>Count-driven original final-extension consumption does not borrow physically absent bytes or accept trailing data.</summary>
    [Fact]
    public void KnownFinalExtensionUsesItsOwnCompleteExtent()
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("short-outer"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out _, out var reason,
            TestContext.Current.CancellationToken), reason);
    }

    /// <summary>The observed extra HAnim bit retains original flags and exact palette data in the specialized program.</summary>
    [Fact]
    public void ObservedHAnimBitPreservesTheSpecializedPalette()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("hanim-observed"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, token);
        var clump = ((RenderWareDffNativeSource)document.NativeSource!).Clump;
        Assert.NotNull(clump.FreshPs2Metadata);
        var bones = Assert.Single(clump.Atomics).SkinData!.Bones;
        Assert.Equal(8, bones[0].Flags);
        Assert.Equal(9, bones[1].Flags);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token), reason);
        Assert.True(DffPs2SkinSceneAdapter.UsesNativeRoute(scene));
        Assert.Equal(bones.Select(static bone => bone.InverseBindMatrix), Assert.Single(scene.Skins).InverseBindMatrices);
        Assert.Equal(8, bones[0].Flags);
        Assert.Equal(9, bones[1].Flags);
        Assert.Empty(scene.Animations);
    }

    /// <summary>General DFF admission does not acquire the PS2-specific observed flag allowance.</summary>
    [Fact]
    public void ObservedHAnimBitStillRefusesTheGeneralDffRoute()
    {
        var token = TestContext.Current.CancellationToken;
        var control = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        Assert.True(DdmNeutralSceneAdapter.TryAdaptSkinnedDffForNativePreview(control, Identity, out _, out var controlReason, token),
            controlReason);
        var document = SkinnedDffFixture.Prepare(DffPs2SkinFixture.OrdinaryDffWithObservedHAnimFlag());
        Assert.False(DdmNeutralSceneAdapter.TryAdaptSkinnedDffForNativePreview(document, Identity, out var scene,
            out var reason, token));
        Assert.Null(scene);
        Assert.Contains("HAnim", reason, StringComparison.Ordinal);
    }

    /// <summary>Additional unproved bits remain a palette refusal even beside the observed PS2 bit.</summary>
    [Theory]
    [InlineData("hanim-unknown04")]
    [InlineData("hanim-unknown10")]
    public void UnknownHAnimBitsDoNotAcquireTheObservedAllowance(string variant)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(variant),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, token);
        Assert.Null(((RenderWareDffNativeSource)document.NativeSource!).Clump.NativePreviewUnsupportedReason);
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token));
        Assert.Null(scene);
        Assert.Contains("HAnim", reason, StringComparison.Ordinal);
    }

    /// <summary>The source draw stream owns winding after exact material and occurrence matching; degenerate windows retain strip parity.</summary>
    [Fact]
    public void OriginalBinMeshWindingSurvivesCompatibilityTriangleDisagreement()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("binmesh-reverse"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, token);
        var geometry = Assert.Single(((RenderWareDffNativeSource)document.NativeSource!).Clump.Geometries);
        Assert.False(RwBinMeshTopology.TryMap(geometry, out _, out _, token)); // Ordinary route remains orientation-strict.
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token), reason);
        Assert.Equal(ReversedCorners, Assert.Single(Assert.Single(scene.Meshes).Primitives).Indices);
    }

    /// <summary>The exact authored root is represented once, outside every joint, through actual native deformation.</summary>
    [Fact]
    public void OriginalCoordinateFrameIsNotDroppedOrAppliedTwice()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("source-root"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, token);
        var frame = ((RenderWareDffNativeSource)document.NativeSource!).Clump.Frames[0];
        Assert.NotEqual(Matrix4x4.Identity, frame.LocalTransform);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token), reason);
        Assert.Equal(frame.LocalTransform, scene.Nodes[Assert.Single(scene.Skins).SkeletonRootNodeIndex!.Value].LocalTransform);
        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(sample, token);
        var actual = sample.Pose.GetWorldPositions(0).ToArray();
        for (var index = 0; index < actual.Length; index++)
        {
            var expected = Vector3.Transform(document.Meshes[0].Primitives[0].Vertices[index].Position, frame.LocalTransform);
            Assert.True(Vector3.Distance(expected, actual[index]) < .00001f);
        }
    }

    /// <summary>An explicitly selected clip replaces only authored joint slots and retains the same source root for independent capture.</summary>
    /// <param name="clipName">Original clip selected by the caller.</param>
    /// <param name="galleryIdle">Whether the model tile uses this clip.</param>
    [Theory]
    [InlineData("skater_m_Idle", true)]
    [InlineData("skater_m_AirIdle", false)]
    public void ExplicitClipSharesSourceRootAndCaptureAdmission(string clipName, bool galleryIdle)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("source-root"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var animation = new SkaAnimation
        {
            Version = 957,
            Flags = 1u << 31,
            Duration = 1,
            HasCompleteThps3Payload = true,
            BoneTracks = Enumerable.Range(0, 2).Select(bone => new SkaBoneTrack
            {
                BoneIndex = bone,
                RotationKeys = [new(0, Quaternion.Identity), new(1, Quaternion.Identity)],
                TranslationKeys = [new(0, Vector3.Zero), new(1, new Vector3(bone + 1, 0, 0))]
            }).ToArray()
        };
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.Name,
            OutputStem = "selected",
            SourceKind = ModelSourceKind.RenderWareDff,
            SkaAnimations = [(clipName, animation)],
            CancellationToken = token
        });
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token), reason);
        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(sample, 0, 1, token);
        var expected = document.Skeletons[0].Bones[0].InverseBindMatrix * Matrix4x4.CreateTranslation(1, 0, 0) *
            document.Skeletons[0].RootTransform;
        var actual = sample.Pose.GetSkinMatrices(0).Span[0];
        Assert.True(Vector3.Distance(Vector3.Transform(Vector3.One, expected), Vector3.Transform(Vector3.One, actual)) < .00001f);
        var capture = new SceneCaptureState(0, 128, 128,
            CameraPose.LookAt(new Vector3(0, 0, -5), Vector3.Zero, Vector3.UnitY),
            CameraLens.Perspective(MathF.PI / 3, .01f, 100), Vector3.Zero, Vector3.UnitY, Vector3.One, 1, false, 0, 1, 0);
        Assert.True(DffSkaAnimationAdmission.CanCapture(document, scene, capture));
        Assert.Equal(clipName, Assert.Single(scene.Animations).Name);
        Assert.False(DffPs2SkinSceneAdapter.CanCaptureRestThumbnail(scene));
        Assert.Equal(galleryIdle, DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene));
    }

    /// <summary>Imports once, closes the source, and retains original triangle/palette domains plus exact GS image bytes.</summary>
    [Fact]
    public void SelectedFileUsesRawTextureAndPreservesIncomingMaskTriangles()
    {
        var token = TestContext.Current.CancellationToken;
        var dff = DffPs2SkinFixture.Dff();
        var txd = DffPs2SkinFixture.Txd();
        using var source = new DffThumbnailCompanionFixture { Primary = dff, Search = (_, _, _) => txd };
        var document = Parse(source, token);
        Assert.Equal(ExpectedReads, source.Reads);
        var native = Assert.IsType<RenderWareDffNativeSource>(document.NativeSource);
        Assert.Null(native.Clump.NativePreviewUnsupportedReason);
        Assert.Null(native.NativeTextureUnsupportedReason);
        var geometry = Assert.Single(native.Clump.Geometries);
        Assert.Equal(0x1018u, geometry.NeversoftGeometry!.IncomingMask);
        Assert.Equal(0xFFFFFFFFu, Assert.Single(geometry.NeversoftGeometry.TriangleMasks.ToArray()));
        source.Dispose();
        Array.Fill(dff, (byte)0);
        Array.Fill(txd, (byte)0);

        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason, token), reason);
        Assert.NotNull(scene);
        Assert.True(DffPs2SkinSceneAdapter.UsesNativeRoute(scene));
        Assert.True(DffPs2SkinSceneAdapter.CanCaptureRestThumbnail(scene));
        Assert.Equal(Identity, scene.SourceIdentity);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(3, primitive.Indices.Count);
        Assert.Equal(document.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Position),
            primitive.Vertices.Select(static vertex => vertex.Position));
        Assert.All(primitive.Vertices, static vertex => Assert.Equal(new Vector4(0, 0, 0, 1), vertex.Color));
        Assert.Equal(native.Clump.Atomics[0].SkinData!.BoneWeights, primitive.SkinInfluences!.Weights);
        Assert.Equal(document.Skeletons[0].Bones.Select(static bone => bone.InverseBindMatrix),
            Assert.Single(scene.Skins).InverseBindMatrices);
        var material = Assert.Single(scene.Materials);
        Assert.True(material.Unlit);
        Assert.Equal(Shared.SceneAlphaMode.Opaque, material.AlphaMode);
        using var image = Image.Load<Rgba32>(Assert.Single(scene.Images).LegacyContent);
        Assert.Equal(new Rgba32(248, 0, 0, 0), image[0, 0]);
        Assert.Equal(new Rgba32(0, 0, 248, 128), image[1, 0]);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptDffForExport(document, out _, out _, token));
        Assert.Equal(ExpectedReads, source.Reads);
    }

    /// <summary>Unknown serialization, active texture animation and unsupported alpha programs keep complete fallback.</summary>
    /// <param name="variant">One independently changed original declaration.</param>
    [Theory]
    [InlineData("unknown-af02")]
    [InlineData("truncated-af02")]
    [InlineData("duplicate-material")]
    [InlineData("unknown-program")]
    [InlineData("animated-texture")]
    [InlineData("blend")]
    [InlineData("binmesh-extra")]
    [InlineData("unknown-controller")]
    [InlineData("duplicate-controller")]
    [InlineData("missing-controller-binding")]
    [InlineData("active-effect")]
    [InlineData("active-atomic")]
    [InlineData("duplicate-atomic")]
    [InlineData("unknown-morph")]
    [InlineData("short-outer-truncated")]
    [InlineData("short-outer-extra")]
    public void UnsupportedSourceProgramNeverPublishesScene(string variant)
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(variant),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Additional mip selection and ambiguous named raster identities cannot silently use the first source image.</summary>
    /// <param name="mip">Declares a nonzero maximum mip level.</param>
    /// <param name="duplicate">Authors two equal names with independent source occurrences.</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void UnrepresentedSamplerOrAmbiguousRasterRefuses(bool mip, bool duplicate)
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(),
            Search = (_, _, _) => DffPs2SkinFixture.Txd(mip, duplicate)
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>A complete exact name and a different suffix-stripped alias cannot select one source raster silently.</summary>
    [Fact]
    public void ExactNameAndStemAliasCollisionRefuses()
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff("suffixed-texture"),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd(aliases: true)
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("ambiguous", reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>PNG transport preserves literal eight-bit GS components, including an entirely transparent source.</summary>
    [Fact]
    public void EightBitSourceHasNoLegacyAlphaOrColorRepair()
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd(rgba8: true)
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        using var image = Image.Load<Rgba32>(Assert.Single(scene.Images).LegacyContent);
        Assert.Equal(new Rgba32(128, 127, 17, 0), image[0, 0]);
        Assert.Equal(new Rgba32(1, 2, 255, 0), image[1, 0]);
    }

    /// <summary>The new material program still refuses a source transform omitted by the merged identity mesh.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SpecializedMaterialDoesNotBypassOriginalFrameAdmission(int variant)
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        var document = Parse(source, TestContext.Current.CancellationToken);
        var clump = Assert.IsType<RenderWareDffNativeSource>(document.NativeSource).Clump;
        var transform = variant switch
        {
            0 => Matrix4x4.CreateTranslation(1, 0, 0),
            1 => Matrix4x4.CreateScale(2) * document.Skeletons[0].RootTransform,
            _ => document.Skeletons[0].RootTransform
        };
        clump.Frames[0] = new RwFrame
        {
            LocalTransform = transform,
            ParentIndex = variant switch
            {
                2 => 0,
                3 => -2,
                _ => -1
            },
            Flags = 0
        };
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("frame", reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Cancellation before import does not read inputs; cancellation before scene copy publishes no partial graph.</summary>
    [Fact]
    public void CancellationRetainsSourceAndDoesNotPublish()
    {
        using var source = new DffThumbnailCompanionFixture
        {
            Primary = DffPs2SkinFixture.Dff(),
            Search = static (_, _, _) => DffPs2SkinFixture.Txd()
        };
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Parse(source, canceled.Token));
        Assert.Empty(source.Reads);
        var document = Parse(source, TestContext.Current.CancellationToken);
        var original = document.Meshes[0].Primitives[0].Skin!.Influences.ToArray();
        Assert.Throws<OperationCanceledException>(() =>
            DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, Identity, out _, out _, canceled.Token));
        Assert.Equal(original, document.Meshes[0].Primitives[0].Skin!.Influences);
        Assert.False(source.Disposed);
    }

    /// <summary>Calls the same parser and companion provider used by selected models, rather than constructing an admitted scene directly.</summary>
    private static ModelDocument Parse(DffThumbnailCompanionFixture source, CancellationToken token) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.Name,
            OutputStem = "selected",
            SourceKind = ModelSourceKind.RenderWareDff,
            CancellationToken = token
        });
}

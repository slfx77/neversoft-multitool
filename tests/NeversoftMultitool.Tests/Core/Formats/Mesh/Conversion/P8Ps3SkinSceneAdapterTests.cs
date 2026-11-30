// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Static native inspection of the existing diffuse projection, without console shader claims.</summary>
public sealed class P8Ps3SkinSceneAdapterTests(TestPaths paths)
{
    [Fact]
    public void PreparedDiffuseAndCorrectedUvsAreCopiedOnceWithoutSourceReads()
    {
        var source = Create();
        var scene = Adapt(source);
        var original = Assert.Single(Assert.Single(source.Meshes).Primitives);
        var actual = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(P8SkinSceneAdapter.Ps3Format, scene.SourceFormat);
        Assert.Equal("selected.pak::models/hero.skin.ps3@3", scene.SourceIdentity);
        Assert.Equal(original.Indices, actual.Indices);
        Assert.Equal(original.Vertices.Select(static vertex => vertex.Position), actual.Vertices.Select(static vertex => vertex.Position));
        Assert.Equal(original.Vertices.Select(static vertex => vertex.Normal), actual.Vertices.Select(static vertex => vertex.Normal));
        Assert.Equal(original.Vertices.Select(static vertex => vertex.Color), actual.Vertices.Select(static vertex => vertex.Color));
        Assert.Equal(new Vector2(.125f, .75f), actual.Vertices[0].TexCoord);
        Assert.Equal(new Vector2(-.25f, -.25f), actual.Vertices[2].TexCoord);
        var raw = Assert.IsType<XbxSceneNativeSource>(source.NativeSource).Scene.Sectors[0].Meshes[0];
        Assert.Equal(new Vector2(.125f, .25f), raw.Vertices[0].TexCoord);
        Assert.Equal(new Vector2(-.25f, 1.25f), raw.Vertices[2].TexCoord);
        var material = Assert.Single(scene.Materials);
        Assert.Equal(new Vector4(.75f, .5f, .25f, 1), material.BaseColor);
        Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
        Assert.True(material.Unlit);
        Assert.True(material.DoubleSided);
        Assert.Null(material.RenderState);
        Assert.Equal(0, material.Texture!.Value.ImageIndex);
        Assert.False(source.Textures[0].NearestFilter);
        var sampler = Assert.Single(scene.Samplers);
        Assert.Equal(SceneTextureFilter.Automatic, sampler.MinFilter);
        Assert.Equal(SceneTextureFilter.Automatic, sampler.MagFilter);
        Assert.Equal(source.Textures[0].PngBytes, Assert.Single(scene.Images).CopyContent());
        Assert.Empty(scene.Skins);
        Assert.Empty(scene.Animations);

        // The source decoder/provider is no longer needed once this complete snapshot is published.
        var savedVertex = actual.Vertices[0];
        var savedImage = scene.Images[0].CopyContent();
        original.Vertices[0] = default;
        original.Indices[0] = 2;
        source.Textures[0].PngBytes![0] = 0;
        source.Materials[0].BaseColor = Vector4.Zero;
        Assert.Equal(savedVertex, actual.Vertices[0]);
        Assert.Equal(0, actual.Indices[0]);
        Assert.Equal(savedImage, scene.Images[0].CopyContent());
        Assert.NotEqual(Vector4.Zero, material.BaseColor);
    }

    [Theory]
    [InlineData(XbxNativeSkinProfile.None)]
    [InlineData(XbxNativeSkinProfile.ThawXen)]
    [InlineData(XbxNativeSkinProfile.Psp)]
    public void OtherNativeFamiliesCannotUseTheProject8DiffuseGate(XbxNativeSkinProfile profile)
    {
        Refused(Create(profile), "exact Project 8");
    }

    [Fact]
    public void Xbox360SkinCannotBindPs3MaterialState()
    {
        Refused(Create(XbxNativeSkinProfile.LaterXen), "original diffuse image");
    }

    [Theory]
    [InlineData("rig")]
    [InlineData("action")]
    [InlineData("skin")]
    [InlineData("morph")]
    public void ExplicitPoseOrDeformationIsNeverSilentlyFrozen(string domain)
    {
        var source = Create();
        var primitive = source.Meshes[0].Primitives[0];
        switch (domain)
        {
            case "rig":
                source.Skeletons.Add(new ModelSkeleton { Name = "selected human" });
                break;
            case "action":
                source.Animations.Add(new ModelAnimation { Name = "selected idle" });
                break;
            default:
                source.Meshes[0].Primitives[0] = new ModelPrimitive
                {
                    Name = primitive.Name,
                    MaterialIndex = primitive.MaterialIndex,
                    Vertices = primitive.Vertices,
                    Indices = primitive.Indices,
                    Skin = domain == "skin" ? new ModelSkinBinding
                    {
                        SkeletonIndex = 0,
                        Influences = [ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)]
                    } : null,
                    MorphTargets = domain == "morph"
                        ? [new ModelMorphTarget { Name = "expression", PositionDeltas = [Vector3.UnitY, Vector3.Zero, Vector3.Zero] }]
                        : null
                };
                break;
        }
        Refused(source, "existing model preview");
        Assert.Same(primitive.Vertices, source.Meshes[0].Primitives[0].Vertices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrForeignDiffuseImageRetainsCompatibility(bool foreign)
    {
        var source = Create();
        if (foreign)
        {
            source.Textures[0] = new ModelTexture
            {
                Name = "other",
                PngBytes = source.Textures[0].PngBytes,
                NativeChecksum = 0x99999999
            };
        }
        else
        {
            source.Materials[0].TextureIndex = null;
        }
        Refused(source, "original diffuse image");
        Assert.Equal(1, source.TriangleCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownRoleOrAdditionalPassCannotMasqueradeAsCompleteDiffuse(bool extraPass)
    {
        var source = Create();
        var raw = Assert.IsType<XbxSceneNativeSource>(source.NativeSource).Scene;
        var original = raw.Materials[0];
        raw.Materials[0] = new XbxMaterial
        {
            Checksum = original.Checksum,
            Passes = extraPass ? [original.Passes[0], original.Passes[0]] : original.Passes,
            NextGenPs3 = extraPass ? original.NextGenPs3 : original.NextGenPs3! with { DiffuseTextureIndex = null }
        };
        Refused(source, "original diffuse image");
    }

    [Fact]
    public void CancellationDoesNotPublishACompleteScene()
    {
        var source = Create();
        SharedDocument? result = null;
        Assert.Throws<OperationCanceledException>(() =>
            P8SkinSceneAdapter.TryAdapt(source, "canceled", out result, out _, new CancellationToken(true)));
        Assert.Null(result);
        Assert.Equal(1, source.TriangleCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalLooseAndArchiveParserReachStaticNativeWithAllDrawsAndDiffuseImages(bool archived)
    {
        var directory = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "MODELS", "SKATER_PRO");
        string[] names = ["pro_hawk.skin.ps3", "pro_hawk.skiv.ps3", "pro_hawk.tex.ps3", "pro_hawk.tvx.ps3"];
        Assert.SkipWhen(names.Any(name => !File.Exists(Path.Combine(directory, name))),
            "Original Project 8 PS3 Hawk skin, geometry and diffuse texture pair are unavailable.");
        SourceDocument document;
        if (archived)
        {
            var entries = names.Select(name => ("models/" + name, File.ReadAllBytes(Path.Combine(directory, name)))).ToArray();
            var (wad, temporary) = ArchiveAssetSourceTests.BuildWadOnDisk(entries);
            ArchiveAssetBackend? owner = null;
            try
            {
                owner = ArchiveAssetBackend.TryOpen(wad);
                Assert.NotNull(owner);
                var entry = owner.FindByPath("models/pro_hawk.skin.ps3");
                Assert.NotNull(entry);
                document = Parse(new ArchiveAssetSource(owner, entry));
            }
            finally
            {
                owner?.FileSystem.Dispose();
                Directory.Delete(temporary, recursive: true);
            }
        }
        else
        {
            document = Parse(new FileSystemAssetSource(Path.Combine(directory, names[0])));
        }

        // Admission after archive retirement proves the native snapshot consumes prepared arrays, not a late reopen.
        Assert.Empty(document.Skeletons);
        Assert.Empty(document.Animations);
        Assert.Equal(7828, document.TriangleCount);
        Assert.Equal(13, document.Meshes.SelectMany(static mesh => mesh.Primitives).Count());
        Assert.Equal(6, document.Textures.Count);
        var scene = Adapt(document);
        var sourceDraws = document.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        var draws = scene.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        Assert.Equal(13, draws.Length);
        Assert.Equal(7828, draws.Sum(static primitive => primitive.Indices.Count / 3));
        for (var i = 0; i < draws.Length; i++)
        {
            Assert.Equal(sourceDraws[i].Indices, draws[i].Indices);
            Assert.Equal(sourceDraws[i].Vertices.Select(static vertex => vertex.TexCoord), draws[i].Vertices.Select(static vertex => vertex.TexCoord));
            Assert.Equal(sourceDraws[i].Vertices.Select(static vertex => vertex.Position), draws[i].Vertices.Select(static vertex => vertex.Position));
            Assert.Equal(sourceDraws[i].MaterialIndex, draws[i].MaterialIndex);
            var materialIndex = Assert.IsType<int>(draws[i].MaterialIndex);
            Assert.NotNull(scene.Materials[materialIndex].Texture);
        }
        Assert.Equal(6, scene.Images.Count);
        for (var i = 0; i < scene.Images.Count; i++)
        {
            Assert.Equal(document.Textures[i].PngBytes, scene.Images[i].CopyContent());
        }
    }

    [CorpusFact]
    public void ProvingGroundRetailBoardKeepsAllFourOriginalBaseBindings()
    {
        var file = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "MODELS", "SKATER_MALE", "BOARD_DEFAULT.SKIN.PS3");
        Assert.SkipWhen(!File.Exists(file), "The original Proving Ground PS3 skateboard is unavailable.");
        var document = Parse(new FileSystemAssetSource(file));
        var scene = Adapt(document);
        Assert.Equal(P8SkinSceneAdapter.ProvingGroundPs3Format, scene.SourceFormat);
        Assert.Equal(4, scene.Materials.Count);
        Assert.All(scene.Materials, material => Assert.NotNull(material.Texture));
    }

    private static SourceDocument Parse(AssetSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source,
        FileName = source.EntryName,
        OutputStem = "pro_hawk",
        SourceKind = ModelSourceKind.XbxScene,
        CancellationToken = TestContext.Current.CancellationToken
    });

    private static SharedDocument Adapt(SourceDocument document)
    {
        Assert.True(P8SkinSceneAdapter.TryAdapt(document, "selected.pak::models/hero.skin.ps3@3",
            out var scene, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.NotNull(scene);
        Assert.Null(reason);
        return scene;
    }

    private static void Refused(SourceDocument document, string message)
    {
        Assert.False(P8SkinSceneAdapter.TryAdapt(document, "source", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains(message, reason, StringComparison.OrdinalIgnoreCase);
    }

    private static SourceDocument Create(XbxNativeSkinProfile profile = XbxNativeSkinProfile.LaterPs3)
    {
        const uint texture = 0x12345678;
        var raw = new ParsedScene
        {
            NativeSkinProfile = profile,
            Links = [],
            Materials =
            [
                new XbxMaterial
                {
                    Checksum = 0xABCDEF01,
                    NumPasses = 1,
                    Passes = [new XbxPass { TextureChecksum = texture, HasColor = true, Color = new Vector3(.75f, .5f, .25f), ColorW = 1 }],
                    NextGenPs3 = new NextGenPs3MaterialInfo(0xCC90770A, [texture], [], [], [], 0)
                }
            ],
            Sectors =
            [
                new XbxSector
                {
                    Meshes =
                    [
                        new XbxMesh
                        {
                            MaterialChecksum = 0xABCDEF01,
                            IsPreTriangulated = true,
                            FaceIndices = [0, 1, 2],
                            Vertices =
                            [
                                new() { Position = Vector3.Zero, TexCoord = new Vector2(.125f, .25f) },
                                new() { Position = Vector3.UnitX, TexCoord = new Vector2(.625f, .75f) },
                                new() { Position = Vector3.UnitY, TexCoord = new Vector2(-.25f, 1.25f) }
                            ]
                        }
                    ]
                }
            ]
        };
        using var image = new Image<Rgba32>(2, 2);
        image[0, 0] = new Rgba32(255, 0, 0, 0);
        image[1, 0] = new Rgba32(0, 255, 0, 128);
        image[0, 1] = new Rgba32(0, 0, 255, 255);
        image[1, 1] = new Rgba32(255, 255, 255, 255);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        var png = stream.ToArray();
        var document = SourceDocument.CreateNative("hero", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(raw, _ => throw new InvalidOperationException("Do not reopen native input.")));
        MeshModelParser.AppendXbxMaterials(document, raw);
        XbxGeometryWriter.PopulateXbxScene(document, raw, checksum =>
        {
            Assert.Equal(texture, checksum);
            return png;
        });
        return document;
    }
}

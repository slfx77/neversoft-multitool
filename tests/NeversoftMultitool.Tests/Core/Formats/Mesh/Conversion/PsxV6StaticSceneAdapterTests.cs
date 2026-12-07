// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the static native profile without source files, graphics resources or portable export changes.</summary>
public sealed class PsxV6StaticSceneAdapterTests
{
    private const string Identity = "archive:17::occurrence:3::same.PSX";

    /// <summary>Preserves exact split-corner order, placement and caller identity in independently owned storage.</summary>
    [Fact]
    public void ExplicitUnlitStaticGeometryRetainsIdentityOrderAndOwnership()
    {
        var source = Fixture();
        var original = source.Meshes[0].Primitives[0];
        var vertices = original.Vertices.ToArray();
        var indices = original.Indices.ToArray();
        var transform = source.Nodes[0].Transform;
        var scene = Adapt(source);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal("PSX", scene.SourceFormat);
        Assert.Equal(Identity, scene.SourceIdentity);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(transform, scene.Nodes[0].LocalTransform);
        Assert.Equal(vertices.Length, primitive.Vertices.Count);
        for (var index = 0; index < vertices.Length; index++)
        {
            Assert.Equal(vertices[index].Position, primitive.Vertices[index].Position);
            Assert.Equal(vertices[index].Normal, primitive.Vertices[index].Normal);
            Assert.Equal(vertices[index].Color, primitive.Vertices[index].Color);
            Assert.Equal(vertices[index].TexCoord, primitive.Vertices[index].TexCoord);
        }
        var lighting = Assert.Single(primitive.Attributes);
        Assert.All(lighting.CopyContent(), static value => Assert.Equal((byte)0, value));
        Assert.Equal(vertices, original.Vertices);
        Assert.Equal(indices, original.Indices);
        Assert.Equal(Vector4.One, source.Materials[0].BaseColor);
        PsxV6StaticSceneAdapter.ValidateScene(scene, TestContext.Current.CancellationToken);

        original.Vertices[0] = vertices[0] with { Position = new Vector3(99), PsxDynamicLighting = true };
        original.Indices[0] = 5;
        source.Nodes.Clear();
        source.Materials[0].BaseColor = Vector4.Zero;
        Assert.Equal(vertices[0].Position, primitive.Vertices[0].Position);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(transform, scene.Nodes[0].LocalTransform);
        Assert.Equal(Vector4.One, scene.Materials[0].BaseColor);
        Assert.Equal((byte)0, lighting.GetTupleBytes(0)[0]);
    }

    /// <summary>Does not interpret an unknown corner or a dynamic corner as source-unlit.</summary>
    /// <param name="mode">A complete unknown, partial unknown or dynamic source attribution.</param>
    [Theory]
    [InlineData("unknown")]
    [InlineData("partial")]
    [InlineData("dynamic")]
    public void SourceLightingMustBeExplicitlyFalseForEveryCorner(string mode)
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        for (var index = 0; index < (mode == "unknown" ? primitive.Vertices.Length : 1); index++)
        {
            primitive.Vertices[index] = primitive.Vertices[index] with
            {
                PsxDynamicLighting = mode == "dynamic" ? true : null
            };
        }
        AssertRejected(source);
    }

    /// <summary>Requires both declared source family and native v6 provenance independently of labels and materials.</summary>
    /// <param name="mode">The incorrect source kind, native revision or absent native declaration.</param>
    [Theory]
    [InlineData("generic")]
    [InlineData("v4")]
    [InlineData("no-source")]
    public void OtherSourceDeclarationsRetainCompatibility(string mode) =>
        AssertRejected(Fixture(mode, mode == "v4" ? (ushort)4 : (ushort)6,
            mode == "generic" ? ModelSourceKind.Generic : ModelSourceKind.Psx));

    /// <summary>Declines unsupported retained domains rather than filtering them or changing the source.</summary>
    /// <param name="domain">The emitted capability or nonneutral surface declaration.</param>
    [Theory]
    [InlineData("skeleton")]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("morph")]
    [InlineData("material-color")]
    [InlineData("material-alpha")]
    [InlineData("material-lit")]
    [InlineData("material-mask")]
    [InlineData("material-blend")]
    [InlineData("texture-binding")]
    [InlineData("unused-texture")]
    [InlineData("unused-material")]
    [InlineData("missing-material")]
    [InlineData("visibility")]
    [InlineData("native-metadata")]
    [InlineData("packet-color")]
    [InlineData("packet-flags")]
    [InlineData("corner-pulse")]
    [InlineData("corner-wibble")]
    public void UnsupportedEmittedDomainsKeepTheOriginalDocument(string domain)
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        var material = source.Materials[0];
        switch (domain)
        {
            case "skeleton": source.Skeletons.Add(new ModelSkeleton { Name = "same" }); break;
            case "animation": source.Animations.Add(new ModelAnimation { Name = "same" }); break;
            case "skin":
                source.Meshes[0].Primitives[0] = Primitive(primitive.Vertices, primitive.Indices,
                    skin: new ModelSkinBinding { SkeletonIndex = 0, Influences = [] });
                break;
            case "morph":
                source.Meshes[0].Primitives[0] = Primitive(primitive.Vertices, primitive.Indices,
                    morphs: [new ModelMorphTarget { Name = "same", PositionDeltas = new Vector3[6] }]);
                break;
            case "material-color": material.BaseColor = new Vector4(.5f, 1, 1, 1); break;
            case "material-alpha": material.BaseColor = new Vector4(1, 1, 1, .5f); break;
            case "material-lit": material.Unlit = false; break;
            case "material-mask": material.AlphaMode = ModelAlphaMode.Mask; break;
            case "material-blend": material.AlphaMode = ModelAlphaMode.Blend; break;
            case "texture-binding": material.TextureIndex = 0; break;
            case "unused-texture": source.Textures.Add(new ModelTexture { Name = "same", PngBytes = [1] }); break;
            case "unused-material": source.Materials.Add(new RenderMaterial { Name = "same", BaseColor = Vector4.Zero }); break;
            case "missing-material": source.Materials.Clear(); break;
            case "visibility":
                source.VisibilityGroups.Add(new ModelVisibilityGroup
                {
                    Id = "same", Label = "same", DefaultEnabled = true, IsEnabled = true,
                    Source = ModelVisibilityGroupSource.AlternateGeometry, SourceReference = "fixture"
                });
                break;
            case "native-metadata": source.NativeMetadata.Add(new PsxColourPulseTableMetadata([])); break;
            case "packet-color": primitive.Vertices[0] = primitive.Vertices[0] with { PsxPacketColor = Vector4.One }; break;
            case "packet-flags": primitive.Vertices[0] = primitive.Vertices[0] with { PsxPrimitiveFlags = Vector3.UnitX }; break;
            case "corner-pulse": primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = 1 }; break;
            case "corner-wibble":
                primitive.Vertices[0] = primitive.Vertices[0] with { TextureWibble = new ModelTextureWibble() };
                break;
            default: throw new ArgumentOutOfRangeException(nameof(domain));
        }
        AssertRejected(source);
    }

    /// <summary>Checks native source effects even when their prepared fallback no longer describes that behavior.</summary>
    /// <param name="effect">The retained source effect, independent of emitted portable colors and surfaces.</param>
    [Theory]
    [InlineData("sprite")]
    [InlineData("stitched")]
    [InlineData("stitched-type")]
    [InlineData("stitch-failure")]
    [InlineData("source-pulse")]
    [InlineData("semi-transparent")]
    [InlineData("semi-transparent-flag")]
    [InlineData("source-wibble")]
    [InlineData("source-texture")]
    [InlineData("source-texture-flag")]
    [InlineData("texture-hash")]
    public void NativeSourceEffectsRemainOnCompatibility(string effect) => AssertRejected(Fixture(effect));

    /// <summary>Rejects color normalization, alpha lowering and nonfinite values without clamping source data.</summary>
    /// <param name="value">The replacement source component.</param>
    /// <param name="alpha">Whether the replacement applies to alpha instead of red.</param>
    [Theory]
    [InlineData(-.01f, false)]
    [InlineData(1.01f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    [InlineData(.999f, true)]
    [InlineData(0f, true)]
    [InlineData(float.NaN, true)]
    public void SourceColorsNeedFiniteNormalizedRgbAndExactlyOpaqueAlpha(float value, bool alpha)
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        var color = primitive.Vertices[0].Color;
        if (alpha)
        {
            color.W = value;
        }
        else
        {
            color.X = value;
        }
        primitive.Vertices[0] = primitive.Vertices[0] with { Color = color };
        AssertRejected(source);
    }

    /// <summary>Leaves malformed indices, directions and transforms under the existing strict structural checks.</summary>
    /// <param name="defect">The malformed geometric or numeric source domain.</param>
    [Theory]
    [InlineData("index")]
    [InlineData("triangle-count")]
    [InlineData("normal")]
    [InlineData("position")]
    [InlineData("transform")]
    [InlineData("material-cutoff")]
    public void MalformedGeometryStillFailsValidation(string defect)
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        switch (defect)
        {
            case "index": primitive.Indices[0] = 6; break;
            case "triangle-count": source.Meshes[0].Primitives[0] = Primitive(primitive.Vertices, [0, 1]); break;
            case "normal": primitive.Vertices[0] = primitive.Vertices[0] with { Normal = new Vector3(0, 0, 2) }; break;
            case "position": primitive.Vertices[0] = primitive.Vertices[0] with { Position = new Vector3(float.NaN) }; break;
            case "transform": source.Nodes[0] = new ModelNode { Name = "same", MeshIndex = 0, Transform = new Matrix4x4() }; break;
            case "material-cutoff": source.Materials[0].AlphaCutoff = float.NaN; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, Identity,
            out _, out _, TestContext.Current.CancellationToken));
    }

    /// <summary>Requires the exact typed stream instead of relying on attribute names or an unlit material.</summary>
    /// <param name="mode">The missing, ambiguous or incorrectly typed source lighting declaration.</param>
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("semantic")]
    [InlineData("domain")]
    [InlineData("component-type")]
    [InlineData("components")]
    [InlineData("normalized")]
    [InlineData("stride")]
    [InlineData("count")]
    [InlineData("dynamic")]
    [InlineData("unknown-byte")]
    [InlineData("color-space")]
    public void SharedLightingDescriptorsCannotBroadenAdmission(string mode)
    {
        var scene = Adapt(Fixture());
        var original = scene.Meshes[0].Primitives[0];
        var attribute = Lighting(mode);
        SceneAttributeStream[] attributes = mode switch
        {
            "missing" => [],
            "duplicate" => [attribute, attribute],
            _ => [attribute]
        };
        var primitive = new ScenePrimitive(original.Name, original.Vertices, original.Indices, 0) { Attributes = attributes };
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(
            Rebuild(scene, primitive: primitive), TestContext.Current.CancellationToken));
    }

    /// <summary>Checks source classification independently of geometry labels and the supplied portable material.</summary>
    /// <param name="metadata">An absent, wrong, incomplete or differently typed source declaration.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"neversoftPsxV6\":true}")]
    [InlineData("{\"neversoftPsxV6\":{\"version\":1,\"sourceVersion\":4}}")]
    [InlineData("{\"neversoftPsxV6\":{\"version\":\"1\",\"sourceVersion\":6}}")]
    [InlineData("{\"neversoftPsxV6\":{\"version\":1,\"sourceVersion\":\"6\"}}")]
    public void SharedProvenanceMustMatchTheStructuralAdapter(string metadata)
    {
        var scene = Adapt(Fixture());
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(
            Rebuild(scene, extrasJson: metadata), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(
            Rebuild(scene, sourceFormat: "same.PSX"), TestContext.Current.CancellationToken));
    }

    /// <summary>Checks native-route descriptors again without trusting a producer's earlier admission.</summary>
    /// <param name="domain">An additional retained shared capability or malformed geometry domain.</param>
    [Theory]
    [InlineData("material")]
    [InlineData("material-effect")]
    [InlineData("texture")]
    [InlineData("image")]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("native-state")]
    [InlineData("layer")]
    [InlineData("presentation")]
    [InlineData("morph")]
    [InlineData("faces")]
    [InlineData("color")]
    [InlineData("normal")]
    [InlineData("index")]
    public void SharedDescriptorsCannotBypassTheStaticProfile(string domain)
    {
        var scene = Adapt(Fixture());
        var original = scene.Meshes[0].Primitives[0];
        var vertices = original.Vertices.ToArray();
        var indices = original.Indices.ToArray();
        if (domain == "color")
        {
            vertices[0] = vertices[0] with { Color = new Vector4(2, 1, 1, 1) };
        }
        if (domain == "normal")
        {
            vertices[0] = vertices[0] with { Normal = new Vector3(0, 0, 2) };
        }
        if (domain == "index")
        {
            indices[0] = 6;
        }
        var primitive = new ScenePrimitive("same", vertices, indices, 0,
            morphTargets: domain == "morph" ? [new SceneMorphTarget("same", new Vector3[6])] : null)
        {
            Attributes = original.Attributes,
            Faces = domain == "faces" ? new SceneFaceList([3, 3], indices) : null
        };
        var material = domain switch
        {
            "material" => new SceneMaterial("same", new Vector4(.5f, 1, 1, 1)),
            "material-effect" => new SceneMaterial("same", Vector4.One) { EmissiveFactor = Vector3.One },
            "texture" => new SceneMaterial("same", Vector4.One, new SceneTextureBinding(0, 0)),
            _ => scene.Materials[0]
        };
        var modified = Rebuild(scene, primitive, [material],
            images: domain == "image" ? [new SceneImage("same", new byte[] { 1 })] : null,
            animations: domain == "animation" ? [new SceneAnimation("same", [])] : null,
            skins: domain == "skin" ? [new SceneSkin("same", [0], [Matrix4x4.Identity])] : null,
            nativeStates: domain == "native-state" ? [new SceneNativeState(new SceneElementRef(SceneElementKind.Document), "nmt.psx", 1, "{}")] : null,
            layers: domain == "layer" ? [new SceneLayerSet("same", "same", [0], true, "nmt.psx")] : null,
            nodes: domain == "presentation" ? [new SceneNode("same", Matrix4x4.Identity, meshIndex: 0,
                presentation: new SceneNodePresentation(isSky: true))] : null);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(modified,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Preserves the exact cancellation token and source buffers at both admission boundaries.</summary>
    [Fact]
    public void CancellationPublishesNothingAndLeavesSourceUntouched()
    {
        var source = Fixture();
        var vertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        var scene = Adapt(source);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var sourceFailure = Assert.Throws<OperationCanceledException>(() => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(
            source, Identity, out _, out _, cancellation.Token));
        var sceneFailure = Assert.Throws<OperationCanceledException>(() => PsxV6StaticSceneAdapter.ValidateScene(scene, cancellation.Token));
        Assert.Equal(cancellation.Token, sourceFailure.CancellationToken);
        Assert.Equal(cancellation.Token, sceneFailure.CancellationToken);
        Assert.Equal(vertices, source.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Builds an emitted rigid two-triangle document and independent minimal native source declarations.</summary>
    /// <param name="effect">An optional deliberately unsupported source declaration.</param>
    /// <param name="version">The native PSX revision.</param>
    /// <param name="kind">The independent emitted source family.</param>
    /// <returns>A synthetic document requiring no files, companions or source decoding.</returns>
    private static ModelDocument Fixture(string effect = "", ushort version = 6, ModelSourceKind kind = ModelSourceKind.Psx)
    {
        var faceFlags = effect switch
        {
            "semi-transparent-flag" => PsxFaceFlags.SemiTransparent,
            "source-texture-flag" => PsxFaceFlags.TexturePayload,
            _ => (ushort)0
        };
        var vertexType = effect switch
        {
            "sprite" => (ushort)0x10,
            "stitched-type" => (ushort)2,
            _ => (ushort)0
        };
        var face = new PsxFace
        {
            Flags = faceFlags,
            IsSemiTransparent = effect == "semi-transparent", IsTextured = effect == "source-texture"
        };
        if (effect == "source-wibble")
        {
            face.TextureWibble = new PsxTextureWibble
            {
                UVelocity = 1, VVelocity = 0, Frequency = 1, StoredZeroUAmplitudes = true,
                StoredZeroVAmplitudes = true, LargestUAmplitude = 0, LargestVAmplitude = 0, Vertices = []
            };
        }
        var file = new PsxMeshFile
        {
            Version = version, Objects = [], MeshNameHashes = [],
            TextureHashes = effect == "texture-hash" ? [1u] : [], HasStitchedReferences = effect == "stitched",
            ColourPulses = effect == "source-pulse" ? [new PsxColourPulse
            {
                ColourIndex = 0, InitialKeyIndex = 0, InitialTimeAccumulator = 0, Keys = []
            }] : [],
            Meshes = [new PsxMesh
            {
                Vertices = [new PsxVertex { Type = vertexType }], Normals = [], Faces = [face],
                StitchFailureCount = effect == "stitch-failure" ? 1 : 0
            }]
        };
        var source = new ModelDocument
        {
            Name = "same", SourceKind = kind, PreserveVertexNormals = true,
            NativeSource = effect == "no-source" ? null : new PsxNativeSource(file,
                _ => throw new InvalidOperationException("Static admission must not resolve textures again."), null)
        };
        source.Materials.Add(new RenderMaterial { Name = "same" });
        ModelVertex[] vertices =
        [
            new(Vector3.Zero, Vector3.UnitZ, new Vector4(.25f, .5f, .75f, 1), Vector2.Zero),
            new(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
            new(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY),
            new(Vector3.Zero, Vector3.UnitZ, new Vector4(.75f, .5f, .25f, 1), Vector2.One),
            new(-Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.Zero),
            new(-Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.Zero)
        ];
        for (var index = 0; index < vertices.Length; index++)
        {
            vertices[index] = vertices[index] with { PsxDynamicLighting = false };
        }
        var mesh = new ModelMesh { Name = "same" };
        mesh.Primitives.Add(Primitive(vertices, [2, 1, 0, 5, 4, 3]));
        source.Meshes.Add(mesh);
        source.Nodes.Add(new ModelNode { Name = "same", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(7, -3, 5) });
        var scene = new ModelScene { Name = "same" };
        scene.RootNodeIndices.Add(0);
        source.Scenes.Add(scene);
        return source;
    }

    /// <summary>Creates one explicit material-bound source primitive with optional unsupported deforming domains.</summary>
    /// <param name="vertices">The borrowed source corner array retained by the synthetic document.</param>
    /// <param name="indices">The exact ordered triangle array.</param>
    /// <param name="skin">An optional deliberately unsupported skin binding.</param>
    /// <param name="morphs">Optional deliberately unsupported morph targets.</param>
    /// <returns>The exact synthetic primitive without fixing any domain.</returns>
    private static ModelPrimitive Primitive(ModelVertex[] vertices, int[] indices, ModelSkinBinding? skin = null,
        IReadOnlyList<ModelMorphTarget>? morphs = null) => new()
    {
        Name = "same", MaterialIndex = 0, Vertices = vertices, Indices = indices, Skin = skin, MorphTargets = morphs
    };

    /// <summary>Asserts a source refusal leaves its emitted arrays and materials intact.</summary>
    /// <param name="source">The deliberately unsupported original document.</param>
    private static void AssertRejected(ModelDocument source)
    {
        var primitive = source.Meshes[0].Primitives[0];
        var vertices = primitive.Vertices.ToArray();
        var indices = primitive.Indices.ToArray();
        var materials = source.Materials.Select(static material => material.BaseColor).ToArray();
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(vertices, primitive.Vertices);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(materials, source.Materials.Select(static material => material.BaseColor));
    }

    /// <summary>Admits one complete fixture while preserving the exact caller-supplied identity.</summary>
    /// <param name="source">The synthetic emitted source document.</param>
    /// <returns>The independently owned shared scene.</returns>
    private static SharedModelDocument Adapt(ModelDocument source)
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Null(reason);
        return scene;
    }

    /// <summary>Creates independently specified descriptor defects without relying on the adapter to generate them.</summary>
    /// <param name="mode">The attribute shape, interpretation or value defect.</param>
    /// <returns>A small owned attribute with a deliberately selected declaration.</returns>
    private static SceneAttributeStream Lighting(string mode)
    {
        var count = mode == "count" ? 5 : 6;
        var components = mode == "components" ? 2 : 1;
        var type = mode == "component-type" ? SceneAttributeComponentType.UInt16 : SceneAttributeComponentType.UInt8;
        var stride = mode == "stride" || components == 2 || type == SceneAttributeComponentType.UInt16 ? 2 : 1;
        var bytes = new byte[count * stride];
        if (mode == "dynamic")
        {
            bytes[0] = 1;
        }
        if (mode == "unknown-byte")
        {
            bytes[0] = 255;
        }
        return new SceneAttributeStream("dynamic-lighting", mode == "semantic" ? "unknown.lighting" : PsxV6SceneAdapter.DynamicLightingSemantic,
            mode == "domain" ? SceneAttributeDomain.Point : SceneAttributeDomain.Vertex, type, components, count, bytes,
            normalized: mode == "normalized", byteStride: stride,
            colorSpace: mode == "color-space" ? SceneColorSpace.Linear : SceneColorSpace.Unknown);
    }

    /// <summary>Replaces exact immutable domains without pruning, lowering or changing the remaining adapter output.</summary>
    /// <param name="source">The admitted baseline descriptor.</param>
    /// <param name="primitive">An optional replacement first primitive.</param>
    /// <param name="materials">Optional replacement surfaces.</param>
    /// <param name="extrasJson">Optional replacement provenance metadata.</param>
    /// <param name="sourceFormat">Optional replacement source-family declaration.</param>
    /// <param name="images">Optional retained images.</param>
    /// <param name="animations">Optional retained animation.</param>
    /// <param name="skins">Optional retained skin palettes.</param>
    /// <param name="nativeStates">Optional retained native state.</param>
    /// <param name="layers">Optional retained source layers.</param>
    /// <param name="nodes">Optional replacement node presentation.</param>
    /// <returns>A newly owned descriptor whose selected malformed or unsupported domain remains observable.</returns>
    private static SharedModelDocument Rebuild(SharedModelDocument source, ScenePrimitive? primitive = null,
        IEnumerable<SceneMaterial>? materials = null, string? extrasJson = null, string? sourceFormat = null,
        IEnumerable<SceneImage>? images = null, IEnumerable<SceneAnimation>? animations = null,
        IEnumerable<SceneSkin>? skins = null, IEnumerable<SceneNativeState>? nativeStates = null,
        IEnumerable<SceneLayerSet>? layers = null, IEnumerable<SceneNode>? nodes = null) =>
        new(sourceFormat ?? source.SourceFormat, source.Name, source.Scenes, nodes ?? source.Nodes,
            primitive is null ? source.Meshes : [new SceneMesh("same", [primitive])], materials ?? source.Materials,
            images: images ?? source.Images, animations: animations ?? source.Animations, sourceIdentity: source.SourceIdentity,
            extrasJson: extrasJson ?? source.ExtrasJson, skins: skins ?? source.Skins,
            nativeStates: nativeStates ?? source.NativeStates, layerSets: layers ?? source.LayerSets);
}

// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks source-backed v3 packet admission and ownership independently of native GPU execution.</summary>
public sealed class PsxV3StaticSceneAdapterTests(TestPaths paths)
{
    private const string Identity = "archive:7::occurrence:12::same.PSX";
    private const string CopcarHash = "f7cf48ba229db493b285ad0b80e710fe73c9e92ae2211063d998333a9eed7bdd";
    private const uint TextureHash = 0x12345678;

    /// <summary>Exercises the production writer before copying exact geometry, packet data, images and source identity.</summary>
    /// <param name="quad">Authors a quad instead of one triangle.</param>
    /// <param name="textured">Retains a real prepared texture binding.</param>
    /// <param name="gouraud">Uses a complete authored RGBs palette instead of flat packet RGB.</param>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void OriginalPacketDomainsSurviveWriterAndOwnedNativeCopy(bool quad, bool textured, bool gouraud)
    {
        var source = Fixture(quad, textured, gouraud);
        var original = Assert.Single(Assert.Single(source.Meshes).Primitives);
        var vertices = original.Vertices.ToArray();
        var indices = original.Indices.ToArray();
        var scene = Adapt(source);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(Identity, scene.SourceIdentity);
        Assert.Contains("neversoftPsxV3", scene.ExtrasJson, StringComparison.Ordinal);
        Assert.DoesNotContain("neversoftPsxV6", scene.ExtrasJson, StringComparison.Ordinal);
        Assert.Equal(quad ? 6 : 3, primitive.Indices.Count);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(vertices.Length, primitive.Vertices.Count);
        Assert.Equal(2, primitive.Attributes.Count);
        for (var index = 0; index < vertices.Length; index++)
        {
            Assert.Equal(vertices[index].Position, primitive.Vertices[index].Position);
            Assert.Equal(vertices[index].Normal, primitive.Vertices[index].Normal);
            Assert.Equal(vertices[index].TexCoord, primitive.Vertices[index].TexCoord);
            Assert.Equal(Vector4.One, primitive.Vertices[index].Color);
            var color = primitive.Attributes[0].GetTupleBytes(index);
            Assert.Equal(vertices[index].PsxPacketColor!.Value.X, BinaryPrimitives.ReadSingleLittleEndian(color));
            Assert.Equal(vertices[index].PsxPacketColor!.Value.Y, BinaryPrimitives.ReadSingleLittleEndian(color[4..]));
            Assert.Equal(vertices[index].PsxPacketColor!.Value.Z, BinaryPrimitives.ReadSingleLittleEndian(color[8..]));
            Assert.Equal(vertices[index].PsxPacketColor!.Value.W, BinaryPrimitives.ReadSingleLittleEndian(color[12..]));
        }
        Assert.Equal(vertices, original.Vertices);
        Assert.True(BinaryPrimitives.ReadSingleLittleEndian(primitive.Attributes[0].GetTupleBytes(0)) > 128f / 255f);
        if (textured)
        {
            // Portable fallback values above one must not be substituted for 8-bit packet values or clamped away.
            Assert.True(vertices[0].Color.X > 1);
            var sampler = Assert.Single(scene.Samplers);
            Assert.Equal(SceneTextureFilter.Nearest, sampler.MinFilter);
            Assert.Equal(SceneTextureFilter.Nearest, sampler.MagFilter);
            Assert.Equal(source.Textures[0].PngBytes, Assert.Single(scene.Images).CopyContent());
            Assert.Equal(source.Materials[original.MaterialIndex].TextureIndex,
                scene.Materials[original.MaterialIndex].Texture!.Value.ImageIndex);
            source.Textures[0].PngBytes![0] = 0;
            Assert.Equal((byte)137, scene.Images[0].CopyContent()[0]);
        }
        var packetBefore = primitive.Attributes[0].CopyContent();
        original.Vertices[0] = original.Vertices[0] with { PsxPacketColor = Vector4.Zero, Color = Vector4.Zero };
        original.Indices[0] = original.Indices[1];
        Assert.Equal(packetBefore, primitive.Attributes[0].CopyContent());
        Assert.Equal(indices, primitive.Indices);
        PsxV6StaticSceneAdapter.ValidateV3Scene(scene, TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(scene, TestContext.Current.CancellationToken));
    }

    /// <summary>Derives the command from the face flags when the original mode byte is zero.</summary>
    [Fact]
    public void ZeroSourceModeKeepsOpaquePacketRendering()
    {
        Assert.Single(Adapt(Fixture(true, true, false, "zero-mode")).Meshes);
    }

    /// <summary>
    ///     Declines commands and original domains that cannot use ordinary opaque packet rendering. Lit sources are
    ///     admitted with the engine light in their packets (PsxStaticItemLightingTests).
    /// </summary>
    /// <param name="defect">A distinct unsupported authored declaration.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("semi-mode")]
    [InlineData("unknown-mode")]
    [InlineData("payload-one")]
    [InlineData("payload-two")]
    [InlineData("semi-face")]
    [InlineData("missing-palette")]
    [InlineData("short-palette")]
    [InlineData("wrong-version")]
    [InlineData("source-animation")]
    public void UnsupportedSourcePacketsKeepCompatibility(string defect)
    {
        var source = Fixture(true, true, defect is "missing-palette" or "short-palette", defect);
        AssertRefused(source);
    }

    /// <summary>Refuses missing or conflicting emitted packet fields instead of using portable-color approximations.</summary>
    /// <param name="defect">An incomplete or unsupported emitted attribute.</param>
    [Theory]
    [InlineData("missing-color")]
    [InlineData("alpha")]
    [InlineData("nan")]
    [InlineData("textured-flag")]
    [InlineData("valid-flag")]
    [InlineData("pulse")]
    public void IncompleteEmittedPacketIsNotAdmitted(string defect)
    {
        var source = Fixture(false, true, false);
        var primitive = source.Meshes[0].Primitives[0];
        var vertex = primitive.Vertices[0];
        primitive.Vertices[0] = defect switch
        {
            "missing-color" => vertex with { PsxPacketColor = null },
            "alpha" => vertex with { PsxPacketColor = new Vector4(1, 1, 1, .5f) },
            "nan" => vertex with { PsxPacketColor = new Vector4(float.NaN, 1, 1, 1) },
            "textured-flag" => vertex with { PsxPrimitiveFlags = new Vector3(0, 0, 1) },
            "valid-flag" => vertex with { PsxPrimitiveFlags = new Vector3(1, 0, 0) },
            "pulse" => vertex with { ColourPulseChannel = 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };
        AssertRefused(source);
    }

    /// <summary>Retains exact cutout texels and threshold while refusing soft-alpha image declarations.</summary>
    [Fact]
    public void CutoutKeepsPixelsAndThresholdWithoutInventingBlending()
    {
        var source = Fixture(false, true, false);
        source.Textures[0] = new ModelTexture { Name = "same", NativeChecksum = TextureHash, PngBytes = CutoutPng() };
        var materialIndex = source.Meshes[0].Primitives[0].MaterialIndex;
        source.Materials[materialIndex].AlphaMode = ModelAlphaMode.Mask;
        source.Materials[materialIndex].AlphaCutoff = .5f;
        var scene = Adapt(source);
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[materialIndex].AlphaMode);
        Assert.Equal(.5f, scene.Materials[materialIndex].AlphaCutoff);
        Assert.Equal(CutoutPng(), scene.Images[0].CopyContent());
        source.Textures[0] = new ModelTexture
        {
            Name = "same",
            NativeChecksum = TextureHash,
            PngBytes = Convert.FromHexString("89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001949444154789C63F828C8CCC0FA5EBE9E5BFF71C3FDA3BCFF0130CF06E53BAF0E820000000049454E44AE426082")
        };
        AssertRefused(source);
    }

    /// <summary>Rejects inconsistent immutable per-face flags before acquiring native vertex bindings.</summary>
    [Fact]
    public void ImmutablePacketFlagsMustBeUniformAcrossEveryTriangle()
    {
        var scene = Adapt(Fixture(false, true, false));
        var primitive = scene.Meshes[0].Primitives[0];
        var flags = primitive.Attributes[1].CopyContent();
        BinaryPrimitives.WriteSingleLittleEndian(flags.AsSpan(4), 1);
        var replacement = new ScenePrimitive(primitive.Name, primitive.Vertices, primitive.Indices, primitive.MaterialIndex,
            SceneColorEncoding.FloatingPoint)
        {
            Attributes = [primitive.Attributes[0], new SceneAttributeStream("primitive-flags",
                PsxV3PacketAttributes.FlagsSemantic, SceneAttributeDomain.Vertex, SceneAttributeComponentType.Float32,
                3, primitive.Vertices.Count, flags)]
        };
        var altered = new SharedModelDocument(scene.SourceFormat, scene.Name, scene.Scenes, scene.Nodes,
            [new SceneMesh("same", [replacement])], scene.Materials, scene.Images, scene.Samplers,
            sourceIdentity: scene.SourceIdentity, extrasJson: scene.ExtrasJson);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateV3Scene(altered, TestContext.Current.CancellationToken));
    }

    /// <summary>Preserves the original copcar's authored animation declaration instead of forcing static native admission.</summary>
    [Fact]
    public void OriginalCopcarAnimationDeclarationRetainsCompatibility()
    {
        var path = paths.SampleBuildsDir is { } root ? Path.Combine(root,
            "Spider-Man (2001-8-20, PC - Final)", "Setup", "data", "data", "copcar.PSX") : null;
        Assert.SkipWhen(path is null || !File.Exists(path), "The fixed original copcar.PSX fixture is unavailable.");
        Assert.Equal(CopcarHash, SourceHash(path));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = "copcar.PSX",
            OutputStem = "copcar",
            SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.Equal(3, native.File.Version);
        Assert.True(native.File.IsSuperModel);
        Assert.Empty(document.Animations);
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(document, path, out _, out _, TestContext.Current.CancellationToken));
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Equal("Animated PSX models are not drawn natively yet.", reason);
        AssertRefused(document);
        Assert.Equal(CopcarHash, SourceHash(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("raw")]
    [InlineData("missing-palette")]
    [InlineData("short-palette")]
    [InlineData("semi-face")]
    [InlineData("lit-mesh")]
    [InlineData("lit-face")]
    [InlineData("source-animation")]
    [InlineData("lod")]
    [InlineData("hierarchy")]
    [InlineData("atlas")]
    public void V4UsesOnlyRigidModulatedPacketsWithinTheResolvedImage(string? defect)
    {
        var source = Fixture(true, true, defect is not "raw", defect, 4);
        if (defect == "atlas")
        {
            var vertices = source.Meshes[0].Primitives[0].Vertices;
            vertices[0] = vertices[0] with { TexCoord = new Vector2(1.25f, .5f) };
        }
        var admitted = PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(source, Identity,
            out var scene, out var reason, TestContext.Current.CancellationToken);
        // A lit source carries the default rig in its packets, and an item draws its own level of detail.
        if (defect is null or "lit-mesh" or "lit-face" or "lod")
        {
            Assert.True(admitted, reason);
            Assert.NotNull(scene);
            Assert.Contains("neversoft.psx.v4.packet-color",
                scene.Meshes[0].Primitives[0].Attributes.Select(static attribute => attribute.Semantic));
            Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateV3Scene(scene, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.False(admitted);
            Assert.Null(scene);
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    /// <summary>Admits a v4 address past an image the GPU texture window can repeat and refuses it past any other.</summary>
    /// <param name="size">The square image's edge in texels.</param>
    /// <param name="repeats">Whether the texture window can repeat that size.</param>
    [Theory]
    [InlineData(8, true)]
    [InlineData(64, true)]
    [InlineData(12, false)]
    public void V4AddressPastTheImageRepeatsOnlyWhereTheTextureWindowCan(int size, bool repeats)
    {
        var source = Fixture(true, true, true, null, 4, () =>
        {
            var rgba = new byte[size * size * 4];
            Array.Fill(rgba, byte.MaxValue);
            return ImageWriter.WritePngToMemory(size, size, rgba);
        });
        var vertices = source.Meshes[0].Primitives[0].Vertices;
        var address = new Vector2(1.25f, .5f);
        vertices[0] = vertices[0] with { TexCoord = address };

        var admitted = PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(source, Identity,
            out var scene, out var reason, TestContext.Current.CancellationToken);

        Assert.Equal(repeats, admitted);
        if (repeats)
        {
            Assert.NotNull(scene);
            Assert.Equal(address, scene.Meshes[0].Primitives[0].Vertices[0].TexCoord);
            Assert.Equal(SceneTextureWrap.Repeat, scene.Samplers[0].WrapU);
        }
        else
        {
            Assert.Equal("PSX v4 packet UVs outside the resolved image require a texture page or atlas.", reason);
        }
    }

    /// <summary>Admits a semi-transparent face with its blend equation and the texture as the GPU reads it.</summary>
    /// <param name="textured">Binds a texture with STP marks instead of drawing flat color.</param>
    /// <param name="revision">The original packet format.</param>
    [Theory]
    [InlineData(false, (ushort)3)]
    [InlineData(true, (ushort)3)]
    [InlineData(false, (ushort)4)]
    [InlineData(true, (ushort)4)]
    public void SemiTransparentFaceKeepsItsBlendEquationAndGpuTexture(bool textured, ushort revision)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(true, textured, revision == 4, "semi-face", revision, MarkedPng);
        SharedModelDocument? scene;
        string? reason;
        var admitted = revision == 4
            ? PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(source, Identity, out scene, out reason, token)
            : PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out scene, out reason, token);
        Assert.True(admitted, reason);
        var material = Assert.Single(scene!.Materials, static candidate => PsxPacketBlend.TryReadRate(candidate, out _));
        Assert.True(PsxPacketBlend.TryReadRate(material, out var rate));
        Assert.Equal(0, rate);
        Assert.True(PsxPacketBlend.IsDeclared(material));
        Assert.True(PsxPacketBlend.HasBlend(scene));
        Assert.Equal(textured ? SceneAlphaMode.Mask : SceneAlphaMode.Opaque, material.AlphaMode);
        if (textured)
        {
            // The scene binds the decoder's texture, not the portable half-alpha bake.
            var binding = material.Texture!.Value;
            Assert.Equal(MarkedPng(), scene.Images[binding.ImageIndex].CopyContent());
            Assert.NotEqual(MarkedPng(), source.Textures[source.Materials.Single(static candidate =>
                candidate.PsxBlend is not null).TextureIndex!.Value].PngBytes);
            Assert.Equal(SceneTextureFilter.Nearest, scene.Samplers[binding.SamplerIndex].MinFilter);
        }
        else
        {
            Assert.Null(material.Texture);
        }
    }

    /// <summary>Keeps a pulsed corner at its stored packet color when one picture is asked for.</summary>
    [Fact]
    public void StillFrameAdmitsPulsedCornersAtTheirStoredColor()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(false, true, false);
        var primitive = source.Meshes[0].Primitives[0];
        primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = 1 };
        var stored = primitive.Vertices[0].PsxPacketColor!.Value;
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out _, out _, token));
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token, stillFrame: true), reason);
        var color = scene.Meshes[0].Primitives[0].Attributes[0].GetTupleBytes(0);
        Assert.Equal(stored.X, BinaryPrimitives.ReadSingleLittleEndian(color));
        Assert.Equal(stored.Y, BinaryPrimitives.ReadSingleLittleEndian(color[4..]));
        Assert.Equal(stored.Z, BinaryPrimitives.ReadSingleLittleEndian(color[8..]));
    }

    /// <summary>Places a coplanar overlay layer by its declared separation and leaves its corners as authored.</summary>
    [Fact]
    public void OverlayLayerMovesItsNodeByTheDeclaredSeparation()
    {
        var source = Fixture(false, true, false);
        var separation = new Vector3(0, 0, .25f);
        source.Meshes[0].Primitives[0].NativeMetadata.Add(
            new MeshDrawOrderMetadata(1, 1, 0, separation.X, separation.Y, separation.Z));
        var authored = source.Nodes.Single(static node => node.MeshIndex == 0).Transform;
        var scene = Adapt(source);
        var placed = Assert.Single(scene.Nodes, static node => node.MeshIndex == 0);
        Assert.Equal(Matrix4x4.CreateTranslation(separation) * authored, placed.LocalTransform);
        Assert.Equal(source.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Position),
            scene.Meshes[0].Primitives[0].Vertices.Select(static vertex => vertex.Position));
    }

    /// <summary>Refuses an overlay declaration that gives no usable rank or separation.</summary>
    /// <param name="rank">The declared draw rank.</param>
    /// <param name="offset">The declared separation along one axis.</param>
    [Theory]
    [InlineData(-1, .25f)]
    [InlineData(1, float.NaN)]
    public void OverlayLayerWithoutARankOrFiniteSeparationIsNotAdmitted(int rank, float offset)
    {
        var source = Fixture(false, true, false);
        source.Meshes[0].Primitives[0].NativeMetadata.Add(new MeshDrawOrderMetadata(rank, rank, 0, 0, 0, offset));
        AssertRefused(source);
    }

    /// <summary>A visibility group is a parse option; the emitted geometry already holds the selected state.</summary>
    [Fact]
    public void VisibilityGroupDeclarationDoesNotDeclineAPacketScene()
    {
        var source = Fixture(false, true, false);
        source.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = "psx.ghost.00000001.000", Label = "hidden apparition", DefaultEnabled = false, IsEnabled = false,
            Source = ModelVisibilityGroupSource.HiddenApparition, SourceReference = "invisible-class mesh 0"
        });
        Assert.Single(Adapt(source).Meshes);
    }

    /// <summary>A face the document does not draw needs no image; a drawn textured face without one is still refused.</summary>
    /// <param name="drawn">Whether the unresolved face is emitted.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyADrawnFaceNeedsItsTexture(bool drawn)
    {
        const uint unresolved = 0x0BADF00D;
        var source = drawn
            ? Fixture(false, true, false, texture: static () => null!)
            : Fixture(false, true, false);
        if (drawn)
        {
            AssertRefused(source);
            return;
        }
        // Another level of detail or a hidden object: in the file, bound by no emitted primitive.
        var file = ((PsxNativeSource)source.NativeSource!).File;
        var face = file.Meshes[0].Faces[0];
        file.Meshes.Add(new PsxMesh
        {
            Flags = 8u, VertexCount = 4, LodNextMeshIndex = ushort.MaxValue,
            Vertices = file.Meshes[0].Vertices, Normals = file.Meshes[0].Normals,
            Faces = [new PsxFace
            {
                Flags = face.Flags, IsQuad = face.IsQuad, IsTextured = true, IsGouraud = face.IsGouraud,
                TextureHash = unresolved, Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3,
                R = face.R, G = face.G, B = face.B, Mode = face.Mode
            }]
        });
        Assert.Single(Adapt(source).Meshes);
    }

    /// <summary>Uses the production geometry writer on one explicitly authored original-format face.</summary>
    /// <param name="quad">Authors four corners instead of three.</param>
    /// <param name="textured">Provides a resolved original texture hash.</param>
    /// <param name="gouraud">Provides per-corner palette indices instead of flat RGB.</param>
    /// <param name="defect">One deliberate source-domain fault.</param>
    /// <param name="revision">The original packet format under test.</param>
    /// <param name="texture">The decoded texture the provider returns; an opaque image when omitted.</param>
    /// <returns>The unchanged emitted document and native declarations.</returns>
    private static ModelDocument Fixture(bool quad, bool textured, bool gouraud, string? defect = null, ushort revision = 3,
        Func<byte[]>? texture = null)
    {
        texture ??= OpaquePng;
        var flags = (ushort)((quad ? 0 : PsxFaceFlags.TriangleBit) | (textured ? PsxFaceFlags.TexturePayload : 0) |
            (gouraud ? PsxFaceFlags.Gouraud : 0) | (defect == "semi-face" ? PsxFaceFlags.SemiTransparent : 0) |
            (defect == "lit-face" ? 4 : 0));
        if (defect == "payload-one")
        {
            flags = (ushort)((flags & ~3) | 1);
        }
        if (defect == "payload-two")
        {
            flags = (ushort)((flags & ~3) | 2);
        }
        var mode = (byte)(0x20 | (quad ? 8 : 0) | (textured ? 4 : 0));
        if (defect == "raw")
        {
            mode |= 1;
        }
        if (defect == "semi-mode")
        {
            mode |= 2;
        }
        if (defect == "unknown-mode")
        {
            mode |= 0x80;
        }
        if (defect == "zero-mode")
        {
            mode = 0;
        }
        Vector4[]? palette = defect switch
        {
            "missing-palette" => null,
            "short-palette" => [Vector4.One],
            _ => [new Vector4(200f / 255, 128f / 255, 64f / 255, 1), Vector4.One,
                new Vector4(.25f, .5f, .75f, 1), new Vector4(.75f, .25f, .5f, 1)]
        };
        var file = new PsxMeshFile
        {
            Version = defect == "wrong-version" ? (ushort)4 : revision,
            HasHierarchy = defect == "hierarchy",
            IsSuperModel = defect == "source-animation",
            ScaleDivisor = 1,
            TranslationDivisor = 1,
            Objects = [new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 }],
            MeshNameHashes = [1],
            TextureHashes = textured ? [TextureHash] : [],
            GouraudPalette = palette,
            Meshes = [new PsxMesh
            {
                Flags = defect == "lit-mesh" ? 4u : 8u, VertexCount = 4,
                LodNextMeshIndex = defect == "lod" ? (ushort)0 : ushort.MaxValue,
                Vertices = [new PsxVertex(), new PsxVertex { X = 1 }, new PsxVertex { Y = 1 }, new PsxVertex { X = 1, Y = 1 }],
                Normals = [new PsxNormal { Z = 1 }],
                Faces = [new PsxFace
                {
                    Flags = flags, IsQuad = quad, IsTextured = textured, IsGouraud = gouraud,
                    IsSemiTransparent = defect == "semi-face", TextureHash = textured ? TextureHash : 0,
                    Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3,
                    R = gouraud ? (byte)0 : (byte)200, G = gouraud ? (byte)1 : (byte)128,
                    B = gouraud ? (byte)2 : (byte)64, Mode = gouraud ? (byte)3 : mode
                }]
            }]
        };
        // Written as a game whose executable carries the default item rig, so lit sources keep their packets.
        var profile = new PsxEngineProfile(6, true);
        var source = new ModelDocument
        {
            Name = "same",
            SourceKind = ModelSourceKind.Psx,
            PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file, _ => texture(), null) { EngineProfile = profile }
        };
        PsxGeometryWriter.PopulatePsx(source, file, _ => texture(),
            context: new PsxGeometryWriter.PsxGeometryWriterContext { EngineProfile = profile });
        return source;
    }

    /// <summary>Requires complete native admission without a compatibility fallback.</summary>
    /// <param name="source">The original parser result.</param>
    /// <returns>The owned admitted scene.</returns>
    private static SharedModelDocument Adapt(ModelDocument source)
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        return scene;
    }

    /// <summary>Checks both an actionable refusal and preservation of original emitted arrays.</summary>
    /// <param name="source">The deliberately unsupported parser result.</param>
    private static void AssertRefused(ModelDocument source)
    {
        var originals = source.Meshes.SelectMany(static mesh => mesh.Primitives).Select(static primitive => primitive.Vertices.ToArray()).ToArray();
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(originals, source.Meshes.SelectMany(static mesh => mesh.Primitives).Select(static primitive => primitive.Vertices.ToArray()).ToArray());
    }

    /// <summary>Hashes one fixed original without reopening it for writes or copying its payload.</summary>
    /// <param name="path">The exact retained fixture path.</param>
    /// <returns>Its lowercase SHA256 identity.</returns>
    private static string SourceHash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }

    /// <summary>Returns an independently encoded four-pixel opaque RGBA8 PNG.</summary>
    /// <returns>Fresh immutable-fixture source bytes.</returns>
    private static byte[] OpaquePng() => Convert.FromHexString("89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001A49444154789C63F828C8FC9FF5BDFC7F6EFDC7FFEF1FE5FD0F0044BD08E35AAC20E50000000049454E44AE426082");

    /// <summary>Returns the opaque image with the PS1 decoder's alpha marks: the zero key, one ordinary entry, two STP entries.</summary>
    /// <returns>Fresh runtime-texture bytes, identical on every call.</returns>
    private static byte[] MarkedPng() => PngExporter.TransformRootRgba8(OpaquePng(), static (_, _, memory) =>
    {
        var pixels = memory.Span;
        pixels[3] = 0;
        pixels[7] = 253;
        pixels[11] = 254;
        pixels[15] = 254;
    });

    /// <summary>Returns independent RGBA8 samples (132,66,33,0) and (66,132,198,255).</summary>
    /// <returns>Fresh original binary-cutout PNG bytes with no soft alpha.</returns>
    private static byte[] CutoutPng() => Convert.FromHexString("89504E470D0A1A0A0000000D4948445200000002000000010806000000F4227F8A0000001149444154789C6368715264706A39F61F000BDC0373B41B24780000000049454E44AE426082");
}

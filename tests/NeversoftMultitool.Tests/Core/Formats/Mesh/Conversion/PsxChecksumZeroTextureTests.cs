// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that texture checksum 0 binds like any other checksum: the engine's texture table keys on the full
///     checksum, so a face whose slot holds 0 draws the library record named 0.
/// </summary>
public sealed class PsxChecksumZeroTextureTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Identity = "archive:7::occurrence:12::zero.PSX";
    private const uint OtherChecksum = 0x12345678;

    /// <summary>A face bound to checksum 0 gets 0 as its identifier only when a record resolves 0.</summary>
    [Fact]
    public void ChecksumZeroIsAnIdentifierOnlyWhenARecordResolvesIt()
    {
        var face = TexturedFace(0, semiTransparent: false);

        Assert.Equal(0u, face.TextureId);
        Assert.Equal(0u, new PsxFaceTextureBinding(_ => OpaquePng()).TextureIdFor(face));
        Assert.Null(new PsxFaceTextureBinding(_ => null).TextureIdFor(face));
        Assert.Null(new PsxFaceTextureBinding(null).TextureIdFor(face));
    }

    /// <summary>A nonzero checksum keeps its identifier whether or not an image resolves, as before.</summary>
    [Fact]
    public void NonzeroChecksumKeepsItsIdentifierWithoutAnImage()
    {
        var face = TexturedFace(OtherChecksum, semiTransparent: true);

        Assert.Equal(OtherChecksum, new PsxFaceTextureBinding(_ => null).TextureIdFor(face));
        Assert.Equal(OtherChecksum, new PsxFaceTextureBinding(null).TextureIdFor(face));
    }

    /// <summary>A face without a texture payload, or whose index is past the table, names no texture even when 0 resolves.</summary>
    [Fact]
    public void UntexturedAndOutOfRangeFacesNameNoTexture()
    {
        var binding = new PsxFaceTextureBinding(_ => OpaquePng());
        var untextured = new PsxFace { Flags = 0x0040, IsSemiTransparent = true };
        var outOfRange = new PsxFace
        {
            Flags = PsxFaceFlags.TexturePayload, IsTextured = true, TextureHash = 0, TextureIndexOutOfRange = true
        };

        Assert.Null(untextured.TextureId);
        Assert.Null(binding.TextureIdFor(untextured));
        Assert.Null(outOfRange.TextureId);
        Assert.Null(binding.TextureIdFor(outOfRange));
        Assert.Equal(new PsxMaterialKey(null, false, false, 0), binding.MaterialKey(outOfRange));
    }

    /// <summary>The provider is asked for checksum 0 once per binding, however many faces and materials use it.</summary>
    [Fact]
    public void ChecksumZeroIsProbedOnce()
    {
        var calls = 0;
        var binding = new PsxFaceTextureBinding(checksum =>
        {
            if (checksum == 0)
            {
                calls++;
            }

            return OpaquePng();
        });
        var face = TexturedFace(0, semiTransparent: false);

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0u, binding.TextureIdFor(face));
            Assert.NotNull(binding.Resolver!(0));
        }

        Assert.Equal(1, calls);
    }

    /// <summary>
    ///     When checksum 0 resolves, the writer emits the face exactly as it emits the same face bound to any other
    ///     checksum with the same image: textured packet, no untextured stand-in, and a material carrying the image.
    /// </summary>
    /// <param name="semiTransparent">Whether the face blends with the background.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvedChecksumZeroDrawsLikeAnyOtherChecksum(bool semiTransparent)
    {
        var zero = Write(TexturedFace(0, semiTransparent), [0], _ => OpaquePng());
        var other = Write(TexturedFace(OtherChecksum, semiTransparent), [OtherChecksum], _ => OpaquePng());

        var zeroCorners = Corners(zero);
        Assert.Equal(Corners(other).Select(Facts), zeroCorners.Select(Facts));
        Assert.All(zeroCorners, static corner => Assert.Equal(1f, corner.Vertex.PsxPrimitiveFlags.X));
        var material = Assert.Single(zeroCorners.Select(static corner => corner.Material).Distinct());
        Assert.NotNull(material.TextureIndex);
        var image = zero.Textures[material.TextureIndex.Value];
        Assert.Equal(0u, image.NativeChecksum);
        Assert.True(image.PngBytes is { Length: > 0 });
        Assert.Equal(semiTransparent, material.PsxBlend is not null);
    }

    /// <summary>An opaque face bound to a resolved checksum 0 is admitted by the native packet route.</summary>
    [Fact]
    public void ResolvedChecksumZeroIsAdmittedByThePacketRoute()
    {
        var document = Write(TexturedFace(0, semiTransparent: false), [0], _ => OpaquePng());

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, Identity, out _, out var reason,
            TestContext.Current.CancellationToken), reason);
    }

    /// <summary>
    ///     When no record resolves 0, a checksum-0 face keeps the untextured stand-in it has always had, and so does a
    ///     face whose index is past the table even though 0 resolves.
    /// </summary>
    /// <param name="semiTransparent">Whether the face blends with the background.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnresolvedChecksumZeroKeepsTheUntexturedStandIn(bool semiTransparent)
    {
        var unresolved = Write(TexturedFace(0, semiTransparent), [0], _ => null);
        var outOfRange = Write(OutOfRange(TexturedFace(0, semiTransparent)), [], _ => OpaquePng());

        foreach (var document in new[] { unresolved, outOfRange })
        {
            var corners = Corners(document);
            var material = Assert.Single(corners.Select(static corner => corner.Material).Distinct());
            Assert.Null(material.TextureIndex);
            Assert.StartsWith("untextured", material.Name, StringComparison.Ordinal);
            Assert.Empty(document.Textures);
            // The stand-in replaces a semi-transparent face's packet with an untextured one; an opaque face keeps
            // its textured packet without an image, which the packet route refuses as before.
            Assert.All(corners, corner => Assert.Equal(semiTransparent ? 0f : 1f, corner.Vertex.PsxPrimitiveFlags.X));
        }

        Assert.Equal(Corners(unresolved).Select(Facts), Corners(outOfRange).Select(Facts));
        if (!semiTransparent)
        {
            Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(unresolved, Identity, out _, out _,
                TestContext.Current.CancellationToken));
        }
    }

    /// <summary>
    ///     Spider-Man levels whose library carries a texture named 0: their checksum-0 faces now carry the library's
    ///     image and the native packet route accepts the file, parsed as the one-picture render parses it.
    /// </summary>
    /// <param name="stem">The level geometry file.</param>
    [Theory]
    [InlineData("dem1_g")]
    [InlineData("l5a3_g")]
    [InlineData("l8a1_g")]
    public void LevelChecksumZeroFacesBindTheLibraryImage(string stem)
    {
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, "The original Spider-Man PlayStation disc files are unavailable.");
        var path = found!;
        var token = TestContext.Current.CancellationToken;
        var source = new FileSystemAssetSource(path);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = false, CancellationToken = token
        });
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        Assert.Contains(file.Meshes.SelectMany(static mesh => mesh.Faces), static face => face.TextureId == 0u);

        var bound = document.Materials
            .Select((material, index) => (Material: material, Index: index))
            .Where(item => item.Material.TextureIndex is { } image && document.Textures[image].NativeChecksum == 0u)
            .ToArray();
        Assert.NotEmpty(bound);
        Assert.All(bound, item => Assert.True(document.Textures[item.Material.TextureIndex!.Value].PngBytes is { Length: > 0 }));
        Assert.Contains(document.Meshes.SelectMany(static mesh => mesh.Primitives),
            primitive => bound.Any(item => item.Index == primitive.MaterialIndex));

        SharedModelDocument? scene;
        string? reason;
        var admitted = file.Version switch
        {
            3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out scene, out reason, token, stillFrame: true),
            4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out scene, out reason, token, stillFrame: true),
            _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(document, path, out scene, out reason, token)
        };
        Assert.True(admitted, reason);
        Assert.NotNull(scene);
    }

    private static PsxFace TexturedFace(uint checksum, bool semiTransparent)
    {
        return new PsxFace
        {
            Flags = (ushort)(PsxFaceFlags.TexturePayload | (semiTransparent ? PsxFaceFlags.SemiTransparent : 0)),
            IsQuad = true, IsTextured = true, IsSemiTransparent = semiTransparent, TextureHash = checksum,
            Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3, R = 200, G = 128, B = 64, Mode = 0x2C
        };
    }

    private static PsxFace OutOfRange(PsxFace face)
    {
        return new PsxFace
        {
            Flags = face.Flags, IsQuad = face.IsQuad, IsTextured = face.IsTextured,
            IsSemiTransparent = face.IsSemiTransparent, TextureHash = 0, TextureIndexOutOfRange = true,
            Index0 = face.Index0, Index1 = face.Index1, Index2 = face.Index2, Index3 = face.Index3,
            R = face.R, G = face.G, B = face.B, Mode = face.Mode
        };
    }

    /// <summary>Runs the production level writer over one flat v3 quad.</summary>
    /// <param name="face">The quad's only face.</param>
    /// <param name="textureTable">The file's texture checksum table.</param>
    /// <param name="provider">Resolves checksums to images.</param>
    /// <returns>The written document.</returns>
    private static ModelDocument Write(PsxFace face, uint[] textureTable, MeshChecksumTextureResolver provider)
    {
        var file = new PsxMeshFile
        {
            Version = 3,
            ScaleDivisor = 1,
            TranslationDivisor = 1,
            Objects = [new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 }],
            MeshNameHashes = [1],
            TextureHashes = textureTable,
            Meshes = [new PsxMesh
            {
                Flags = 8u, VertexCount = 4, LodNextMeshIndex = ushort.MaxValue,
                Vertices = [new PsxVertex(), new PsxVertex { X = 1 }, new PsxVertex { Y = 1 }, new PsxVertex { X = 1, Y = 1 }],
                Normals = [new PsxNormal { Z = 1 }],
                Faces = [face]
            }]
        };
        var document = new ModelDocument
        {
            Name = "zero",
            SourceKind = ModelSourceKind.Psx,
            PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file, provider, null)
        };
        PsxGeometryWriter.PopulatePsx(document, file, provider);
        return document;
    }

    private static (ModelVertex Vertex, RenderMaterial Material)[] Corners(ModelDocument document)
    {
        return document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.Vertices.Select(vertex => (vertex, document.Materials[primitive.MaterialIndex])))
            .ToArray();
    }

    private static string Facts((ModelVertex Vertex, RenderMaterial Material) corner)
    {
        var vertex = corner.Vertex;
        return string.Join('|', vertex.Position, vertex.Color, vertex.TexCoord, vertex.PsxPacketColor,
            vertex.PsxPrimitiveFlags, vertex.PsxUntexturedBlendRate, corner.Material.AlphaMode, corner.Material.DoubleSided,
            corner.Material.PsxBlend?.Rate);
    }

    /// <summary>Returns an independently encoded four-pixel opaque RGBA8 PNG.</summary>
    /// <returns>Fresh image bytes.</returns>
    private static byte[] OpaquePng() => Convert.FromHexString(
        "89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001A49444154789C63F828C8FC9FF5BDFC7F6EFDC7FFEF1FE5FD0F0044BD08E35AAC20E50000000049454E44AE426082");
}

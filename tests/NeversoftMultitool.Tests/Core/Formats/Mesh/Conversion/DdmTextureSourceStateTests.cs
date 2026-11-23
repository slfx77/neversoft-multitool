using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises Xbox byte layouts and source bindings independently of GPU rendering.</summary>
public sealed class DdmTextureSourceStateTests
{
    /// <summary>Headers follow their authored pointers, not sequential payload size or logical texture index.</summary>
    [Fact]
    public void XboxPointersRetainDetailExtensionAndLogicalIndices()
    {
        var bytes = CreateCompanion();
        var headers = PsxLibraryLookup.EnumerateXboxTextureHeaders(bytes);
        Assert.Equal(new uint[] { 7, 3 }, headers.Select(static header => header.Index));
        Assert.Equal(256, headers[0].Offset);
        Assert.Equal(128, headers[1].Offset);
        Assert.Equal(0u, headers[0].DetailIndex);
        Assert.Equal(6f, headers[0].DetailUvScale);
        Assert.Equal(284, headers[0].TextureOffset);
        Assert.Equal("DetailWood", Assert.Single(PsxHashEnumerator.EnumerateAllHashes(bytes)!.DetailTextureNames!));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(84), 20);
        Assert.Throws<InvalidDataException>(() => PsxLibraryLookup.EnumerateXboxTextureHeaders(bytes));
    }

    /// <summary>Same flags with a different detail binding remain ambiguous even after a later repeated header.</summary>
    [Fact]
    public void ConflictingDetailDeclarationsCannotReviveALogicalIndex()
    {
        var states = DdmTextureSourceCatalog.Index(
        [
            new PsxTextureHeader { Index = 7, Unk = 0x200, DetailIndex = 0, DetailUvScale = 1 },
            new PsxTextureHeader { Index = 7, Unk = 0x200, DetailIndex = 0, DetailUvScale = 6 },
            new PsxTextureHeader { Index = 7, Unk = 0x200, DetailIndex = 0, DetailUvScale = 1 },
            new PsxTextureHeader { Index = 3, Unk = 0x200, DetailIndex = 42, DetailUvScale = 2 }
        ], ["DetailWood"]);
        Assert.Null(states[7]);
        var unresolved = Assert.IsType<DdmTextureSourceState>(states[3]);
        Assert.True(unresolved.HasDetail);
        Assert.Equal(42u, unresolved.DetailIndex);
        Assert.Null(unresolved.DetailName);
    }

    /// <summary>Sampler bits are independent of the authored polygon-offset units.</summary>
    /// <param name="flags">Original texture header flags.</param>
    /// <param name="u">Expected U clamp.</param>
    /// <param name="v">Expected V clamp.</param>
    /// <param name="mip">Expected linear mip interpolation.</param>
    /// <param name="bias">Whether source polygon offset is active.</param>
    [Theory]
    [InlineData(0u, false, false, false, false)]
    [InlineData(2u, true, false, false, false)]
    [InlineData(4u, false, true, false, false)]
    [InlineData(0x96u, true, true, true, true)]
    public void SamplerAndBiasKeepIndependentSourceMeanings(uint flags, bool u, bool v, bool mip, bool bias)
    {
        var state = new DdmTextureSourceState(flags, null, null, null);
        Assert.Equal(u, state.ClampU);
        Assert.Equal(v, state.ClampV);
        Assert.Equal(mip, state.LinearMipFilter);
        Assert.Equal(bias, state.HasPolygonOffset);
        Assert.Equal(bias ? -1.5f : 0, state.PolygonOffsetFactor);
        Assert.Equal(bias ? -6f : 0, state.PolygonOffsetUnits);
    }

    /// <summary>Only the exact detail-relative path is requested and multiple headers share the retained original payload.</summary>
    [Fact]
    public void DetailLookupRetainsEveryEncodedMipWithoutBasenameFallback()
    {
        var original = CreateDds();
        var source = new DetailSource(original);
        var states = DdmTextureSourceCatalog.Read(CreateCompanion(), source, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "detail/DetailWood.dds" }, source.Requests);
        Assert.Same(original, states[7]!.DetailDds);
        Assert.Same(states[7]!.DetailDds, states[3]!.DetailDds);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(states[3]!.DetailDds!.AsSpan(28)));
        Assert.Equal(144, states[7]!.DetailDds!.Length);
    }

    /// <summary>The real loose-file detail path survives observation, and every consumed byte or availability change invalidates artwork.</summary>
    [Fact]
    public void ObservedFileSystemDetail_PreservesLookupAndInvalidatesChangedOrMissingBytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Nmt_DdmDetail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "detail"));
        try
        {
            var original = CreateDds();
            var input = Path.Combine(directory, "map.ddm");
            var detail = Path.Combine(directory, "detail", "DetailWood.dds");
            File.WriteAllBytes(input, [1]);
            File.WriteAllBytes(detail, original);
            // A same-basename file outside the declared detail directory is never a replacement.
            File.WriteAllBytes(Path.Combine(directory, "DetailWood.dds"), [99]);
            var source = new FileSystemAssetSource(input);
            Assert.Equal(original, DdmTextureSourceCatalog.Read(CreateCompanion(), source)[7]!.DetailDds);
            var first = ReadObserved();
            Assert.Equal(original, first.Bytes);
            Assert.Equal(first.Key, ReadObserved().Key);
            original[^1] ^= 1;
            File.WriteAllBytes(detail, original);
            var changed = ReadObserved();
            Assert.Equal(original, changed.Bytes);
            Assert.NotEqual(first.Key, changed.Key);
            File.Delete(detail);
            var missing = ReadObserved();
            Assert.Null(missing.Bytes);
            Assert.NotEqual(changed.Key, missing.Key);
            File.WriteAllBytes(detail, original);
            Assert.Equal(changed.Key, ReadObserved().Key);

            (ThumbnailCacheKey Key, byte[]? Bytes) ReadObserved()
            {
                using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
                Assert.Null(observed.FileSystemPath);
                observed.ReadBytes();
                var states = DdmTextureSourceCatalog.Read(CreateCompanion(), observed, TestContext.Current.CancellationToken);
                Assert.Same(states[7]!.DetailDds, states[3]!.DetailDds);
                return (Assert.IsType<ThumbnailCacheKey>(observed.Complete(
                    new AssetReference("original", "map.ddm", "entry:0"), "detail-recipe", 512)), states[7]!.DetailDds);
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Relative-read failure and cancellation retain the observer's refusal to publish incomplete identities.</summary>
    [Fact]
    public void ObservedDetailFailureOrCancellation_CannotPublishAnIncompleteIdentity()
    {
        var source = new DetailSource(CreateDds()) { FailRead = true };
        using (var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken))
        {
            observed.ReadBytes();
            Assert.Throws<IOException>(() => DdmTextureSourceCatalog.Read(CreateCompanion(), observed));
            Assert.Throws<InvalidOperationException>(() => observed.Complete(
                new AssetReference("original", "map.ddm"), "detail-recipe", 512));
        }
        source.Requests.Clear();
        using var cancellation = new CancellationTokenSource();
        using var canceled = new MeshThumbnailIdentitySource(source, cancellation.Token);
        canceled.ReadBytes();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => DdmTextureSourceCatalog.Read(CreateCompanion(), canceled));
        Assert.Empty(source.Requests);
        Assert.Throws<OperationCanceledException>(() => canceled.Complete(
            new AssetReference("original", "map.ddm"), "detail-recipe", 512));
    }

    /// <summary>The original shader's direct diffuse is preserved; raw material bytes and bounds remain available separately.</summary>
    [Fact]
    public void WriterUsesVertexDiffuseAndRetainsOriginalDdsSphereAndDetailState()
    {
        var sourceDds = CreateDds();
        var state = new DdmTextureSourceState(0x296, 0, 6, "DetailWood") { DetailDds = sourceDds };
        var material = new DdmMaterial
        {
            Name = "source", TextureName = "base", PsxTextureIndex = 7,
            DiffuseR = 16, DiffuseG = 32, DiffuseB = 64, DiffuseA = 127
        };
        var obj = new DdmObject
        {
            Name = "object", BBoxCenterX = 4, BBoxCenterY = 5, BBoxCenterZ = 6, SphereRadius = 99,
            Materials = [material], Indices = [0, 1, 2], Splits = [new DdmSplit(0, 0, 3)],
            Vertices =
            [
                new DdmVertex(0, 0, 0, 0, 0, 1, 40, 80, 120, 160, 0, 0),
                new DdmVertex(1, 0, 0, 0, 0, 1, 40, 80, 120, 160, 1, 0),
                new DdmVertex(0, 1, 0, 0, 0, 1, 40, 80, 120, 160, 0, 1)
            ]
        };
        var document = new ModelDocument { Name = "source", SourceKind = ModelSourceKind.Ddm };
        document.Materials.Add(new RenderMaterial { Name = "source" });
        DdmGeometryWriter.PopulateDdm(document, new DdmFile { Objects = [obj] },
            new Dictionary<string, byte[]> { ["base"] = sourceDds },
            textureStates: new Dictionary<uint, DdmTextureSourceState?> { [7] = state });

        var output = Assert.Single(document.Materials);
        Assert.Equal(Vector4.One, output.BaseColor);
        Assert.Equal(new Vector4(40, 80, 120, 160) / 255f, document.Meshes[0].Primitives[0].Vertices[0].Color);
        var metadata = Assert.IsType<DdmBlendRenderMetadata>(Assert.Single(output.NativeMetadata));
        Assert.Equal((16, 32, 64, 127), ((int)metadata.DiffuseR, (int)metadata.DiffuseG, (int)metadata.DiffuseB, (int)metadata.DiffuseA));
        Assert.Equal(new Vector3(4, 5, 6), metadata.SourceSphereCenter);
        Assert.Equal(new Vector3(-4, -5, 6), metadata.LocalSphereCenter);
        Assert.Equal(99, metadata.SourceSphereRadius);
        Assert.Same(sourceDds, metadata.OriginalTextureDds);
        Assert.Same(state, metadata.TextureState);
        Assert.NotNull(metadata.OriginalTexturePng);
        var texture = Assert.Single(document.Textures);
        Assert.Equal(ModelTextureWrap.ClampToEdge, texture.WrapU);
        Assert.Equal(ModelTextureWrap.ClampToEdge, texture.WrapV);
        Assert.Contains("MODULATE2X", metadata.PortableApproximation, StringComparison.Ordinal);
        Assert.Contains("polygon-offset", metadata.PortableApproximation, StringComparison.Ordinal);
    }

    /// <summary>Data retention cannot accidentally admit stages that the current native route does not implement.</summary>
    /// <param name="flags">Source declaration requiring a later native stage/depth implementation.</param>
    /// <param name="reasonFragment">Specific expected capability gap.</param>
    [Theory]
    [InlineData(0x200u, "detail-texture")]
    [InlineData(0x10u, "polygon offset")]
    public void RetainedDetailAndBiasRemainExplicitNativeGaps(uint flags, string reasonFragment)
    {
        var document = DdmWorldTestFixture.Placed();
        document.Materials[0].NativeMetadata.Clear();
        document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 7, "No_Texture_Map", 255, 255, 255, 255)
        {
            PsxTextureFlags = flags, SourceAlphaMode = DdmSourceAlphaMode.Opaque,
            TextureState = new DdmTextureSourceState(flags, null, null, null)
        });
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, "source.ddm", out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains(reasonFragment, reason, StringComparison.Ordinal);
    }

    /// <summary>A known DDS alpha class cannot conceal an absent or conflicting companion stage declaration.</summary>
    [Fact]
    public void MissingTextureDeclarationRemainsANativeGapEvenWithKnownAlpha()
    {
        var document = DdmWorldTestFixture.Placed();
        document.Materials[0].NativeMetadata.Clear();
        document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 7, "base", 255, 255, 255, 255)
        {
            SourceAlphaMode = DdmSourceAlphaMode.Cutout, SourceAlphaBits = 1, TextureDeclarationUnresolved = true
        });
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, "source.ddm", out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("missing or ambiguous", reason, StringComparison.Ordinal);
    }

    private static byte[] CreateCompanion()
    {
        var bytes = new byte[320];
        Write(0, 0x00020006);
        Write(4, 16);
        Write(16, uint.MaxValue);
        Write(32, uint.MaxValue);
        Write(36, 1);
        Encoding.ASCII.GetBytes("DetailWood").CopyTo(bytes, 40);
        Write(76, 0);
        Write(80, 2);
        Write(84, 256);
        Write(88, 128);
        Header(256, 7);
        Header(128, 3);
        return bytes;

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        void Header(int offset, uint index)
        {
            Write(offset, 0x296);
            Write(offset + 4, 256);
            Write(offset + 12, index);
            Write(offset + 16, 0x00040004);
            Write(offset + 20, 0);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 24), 6);
        }
    }

    internal static byte[] CreateDds()
    {
        var bytes = new byte[144];
        "DDS "u8.CopyTo(bytes);
        Write(4, 124);
        Write(8, 0xA1007);
        Write(12, 4);
        Write(16, 4);
        Write(20, 8);
        Write(28, 2);
        Write(76, 32);
        Write(80, 4);
        Write(84, 0x31545844);
        Write(108, 0x401008);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(128), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(136), 0x07E0);
        return bytes;

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    private sealed class DetailSource(byte[] detail) : AssetSource
    {
        public List<string> Requests { get; } = [];
        internal bool FailRead { get; init; }
        public override string DisplayName => "retained::map.ddm";
        public override string EntryName => "map.ddm";
        public override byte[] ReadBytes() => [];
        public override bool CompanionExists(string nameWithExtension) => false;
        public override byte[]? TryReadCompanion(string nameWithExtension) => null;
        public override byte[]? TryReadRelativeCompanion(string relativePath)
        {
            Requests.Add(relativePath);
            if (FailRead)
            {
                throw new IOException("Original detail read failed.");
            }
            return relativePath == "detail/DetailWood.dds" ? detail : null;
        }
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => null;
    }
}

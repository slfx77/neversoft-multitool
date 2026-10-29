// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks original ordinal bindings, separate bank ownership and the Warehouse ARGB32 texture profile.</summary>
public sealed class DdmOrdinalTextureBindingTests
{
    /// <summary>Repeated names retain distinct physical bytes while legacy name lookup remains first-wins and lazy.</summary>
    /// <param name="loose">Whether original TOC-order capture is used instead of complete archive capture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalSlotsPreserveDuplicatePayloadsAndLegacyLookup(bool loose)
    {
        using var cache = DdxCompanionTextureCache.Create(new MemoryStream(DdxRetainedFixture.Build(
            ("Wire.dds", new byte[] { 1 }), ("WIRE.dds", new byte[] { 2 }), ("unused.dds", new byte[] { 3 }))),
            loose, TestContext.Current.CancellationToken);
        Assert.Equal(0, cache.MaterializedCount);
        Assert.Equal(new byte[] { 2 }, cache.GetOriginalEntry(1).Value);
        Assert.Equal(1, cache.MaterializedCount);
        Assert.Equal(new byte[] { 1 }, cache["wire"]);
        Assert.Same(cache["wire"], cache.GetOriginalEntry(0).Value);
        Assert.Same(cache.GetOriginalEntry(1).Value, cache.GetOriginalEntry(1).Value);
        Assert.Equal(2, cache.MaterializedCount);
        Assert.Equal(2, cache.Count);
        Assert.Throws<InvalidDataException>(() => cache.GetOriginalEntry(-1));
        Assert.Throws<InvalidDataException>(() => cache.GetOriginalEntry(3));
        cache.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cache.GetOriginalEntry(0));
    }

    /// <summary>A sentinel display name still binds its logical PSX index; the same name in an object bank uses that bank's bytes.</summary>
    [Fact]
    public void ObservedPlacedParserUsesLogicalMappingAndSeparateObjectBank()
    {
        var level = ArgbDds(new Rgba32(250, 10, 20, 128));
        var objects = ArgbDds(new Rgba32(20, 240, 30, 64));
        var source = new DdmObservedParserFixtureSource();
        source.Companions["sample.psx"] = LayoutWithTextures("sample", [7, 0]);
        source.Companions["sample.ddx"] = DdxRetainedFixture.Build(("unused.dds", new byte[] { 1 }), ("Wire.dds", level));
        source.Companions["sample_o.ddm"] = DdmObservedParserFixtureSource.CreateDdm("objects");
        source.Companions["sample_o.psx"] = LayoutWithTextures("objects", [0]);
        source.Companions["sample_o.ddx"] = DdxRetainedFixture.Build(("Wire.dds", objects));

        var (document, firstKey) = Read();
        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(2, document.Materials.Count);
        var levelState = Assert.Single(document.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>());
        var objectState = Assert.Single(document.Materials[1].NativeMetadata.OfType<DdmBlendRenderMetadata>());
        Assert.Equal("Wire", levelState.TextureName);
        Assert.Equal(0u, levelState.PsxTextureIndex);
        Assert.Equal(1, levelState.TextureState!.TextureOrdinal);
        Assert.Equal(level, levelState.OriginalTextureDds);
        Assert.Equal(objects, objectState.OriginalTextureDds);
        Assert.Equal(DdmSourceAlphaMode.AlphaBlend, objectState.SourceAlphaMode);
        Assert.True(DdmNativeSceneAdapter.TryAdapt(document, "source", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(2, scene.Images.Count);
        Assert.Single(source.Reads, name => name == "sample_o.ddx");

        source.Companions["sample_o.ddx"] = DdxRetainedFixture.Build(("Wire.dds", level));
        Assert.NotEqual(firstKey, Read().Key);
        source.Companions.Remove("sample_o.ddx");
        var missing = Read();
        Assert.NotEqual(firstKey, missing.Key);
        Assert.False(DdmNativeSceneAdapter.TryAdapt(missing.Document, "source", out _, out _,
            TestContext.Current.CancellationToken));

        (ModelDocument Document, ThumbnailCacheKey Key) Read()
        {
            using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
            var prepared = Parse(observed);
            return (prepared, Assert.IsType<ThumbnailCacheKey>(observed.Complete(
                new AssetReference("original", "sample.ddm"), "ordinal-recipe", 512)));
        }
    }

    /// <summary>A missing physical slot cannot silently select an unrelated same-named texture.</summary>
    [Fact]
    public void MissingPhysicalSlotRefusesInsteadOfNameFallback()
    {
        var source = new DdmObservedParserFixtureSource();
        source.Companions["sample.psx"] = LayoutWithTextures("sample", [7, 0]);
        source.Companions["sample.ddx"] = DdxRetainedFixture.Build(("No_Texture_Map.dds", ArgbDds(new Rgba32(1, 2, 3, 4))));
        Assert.Throws<InvalidDataException>(() => Parse(source));
    }

    /// <summary>An additive flag cannot turn an unresolved sentinel declaration into an untextured native surface.</summary>
    /// <param name="conflicting">Whether the logical index has conflicting physical slots instead of no texture catalog.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdditiveSentinelWithUnresolvedDeclarationRemainsUnsupported(bool conflicting)
    {
        var source = new DdmObservedParserFixtureSource();
        BinaryPrimitives.WriteUInt32LittleEndian(source.ReadBytes().AsSpan(304), 1);
        if (conflicting)
        {
            source.Companions["sample.psx"] = LayoutWithTextures("sample", [0, 0]);
        }
        source.Companions["sample.ddx"] = DdxRetainedFixture.Build(
            ("Wire.dds", ArgbDds(new Rgba32(1, 2, 3, 128))),
            ("WIRE.dds", ArgbDds(new Rgba32(4, 5, 6, 128))));

        var document = Parse(source);
        var state = Assert.Single(Assert.Single(document.Materials).NativeMetadata.OfType<DdmBlendRenderMetadata>());
        Assert.Equal("No_Texture_Map", state.TextureName);
        Assert.Equal(DdmSourceAlphaMode.Additive, state.SourceAlphaMode);
        Assert.True(state.TextureDeclarationUnresolved);
        Assert.False(DdmNativeSceneAdapter.TryAdapt(document, "source", out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("missing or ambiguous", reason, StringComparison.Ordinal);
    }

    /// <summary>The exact DDS masks establish eight alpha bits and every authored mip preserves byte-valued BGRA pixels.</summary>
    [Fact]
    public void Argb32PreservesAlphaAndOriginalMipPixels()
    {
        var bytes = ArgbDds(new Rgba32(250, 10, 20, 128));
        Assert.Equal((byte)8, DdmSourceMaterialState.ReadAlphaBits(bytes));
        Assert.Equal(DdmSourceAlphaMode.AlphaBlend, DdmSourceMaterialState.Resolve(0, 8, 0));
        var image = DdmNativeTexture.Decode("oilspill-profile", bytes, TestContext.Current.CancellationToken);
        using var top = Image.Load<Rgba32>(image.CopyContent());
        using var lower = Image.Load<Rgba32>(Assert.Single(image.MipLevels).CopyContent());
        Assert.Equal(new Rgba32(250, 10, 20, 128), top[0, 0]);
        Assert.Equal(new Rgba32(3, 4, 5, 6), lower[0, 0]);
        Assert.Equal((2, 2), (top.Width, top.Height));
        Assert.Equal((1, 1), (lower.Width, lower.Height));
    }

    /// <summary>Native PNG encoding preserves straight RGB beneath zero alpha, row order and the borrowed DDS bytes.</summary>
    [Fact]
    public void Argb32PreservesTransparentColorsAndSourceBytes()
    {
        var bytes = ArgbDds(new Rgba32(203, 41, 17, 0));
        new byte[] { 73, 29, 151, 1, 211, 83, 47, 128, 19, 227, 101, 255 }.CopyTo(bytes, 132);
        var original = (byte[])bytes.Clone();
        var image = DdmNativeTexture.Decode("straight-alpha", bytes, TestContext.Current.CancellationToken);
        using var top = Image.Load<Rgba32>(image.CopyContent());
        Assert.Equal((2, 2), (top.Width, top.Height));
        Assert.Equal(new Rgba32(203, 41, 17, 0), top[0, 0]);
        Assert.Equal(new Rgba32(151, 29, 73, 1), top[1, 0]);
        Assert.Equal(new Rgba32(47, 83, 211, 128), top[0, 1]);
        Assert.Equal(new Rgba32(101, 227, 19, 255), top[1, 1]);
        Assert.Equal(original, bytes);
    }

    /// <summary>Related but unproved uncompressed descriptors remain unsupported.</summary>
    /// <param name="offset">DDS descriptor word to change.</param>
    /// <param name="value">Unproved replacement value.</param>
    [Theory]
    [InlineData(80, 0x40u)]
    [InlineData(88, 24u)]
    [InlineData(92, 0xffu)]
    [InlineData(104, 0u)]
    public void UnprovedUncompressedDescriptorsRemainUnknown(int offset, uint value)
    {
        var bytes = ArgbDds(new Rgba32(1, 2, 3, 255));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        Assert.Null(DdmSourceMaterialState.ReadAlphaBits(bytes));
        Assert.Throws<InvalidDataException>(() => DdmNativeTexture.Decode("unknown", bytes, TestContext.Current.CancellationToken));
    }

    /// <summary>Uses the actual placed parser with source-owned companion discovery.</summary>
    /// <param name="source">The original primary asset and its companion namespace.</param>
    /// <returns>The complete prepared document after companion caches retire.</returns>
    private static ModelDocument Parse(NeversoftMultitool.Core.Formats.AssetSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source,
        FileName = "sample.ddm",
        OutputStem = "sample",
        SourceKind = ModelSourceKind.Ddm,
        HasPlacedPsxCompanion = true,
        CancellationToken = TestContext.Current.CancellationToken
    });

    /// <summary>Appends independent Xbox texture headers in physical order to the existing layout fixture.</summary>
    /// <param name="name">The existing geometry fixture's authored name.</param>
    /// <param name="logicalIndices">The logical material index declared at each physical texture slot.</param>
    /// <returns>A version-six companion with independent layout and texture tables.</returns>
    private static byte[] LayoutWithTextures(string name, uint[] logicalIndices)
    {
        var prefix = DdmObservedParserFixtureSource.CreatePsx(name, 0, 0, 0);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(prefix);
        var names = checked((int)logicalIndices.Max() + 1);
        writer.Write(names);
        writer.Write(new byte[names * 4]);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(logicalIndices.Length);
        var start = checked((uint)stream.Position + (uint)logicalIndices.Length * 4);
        for (var index = 0; index < logicalIndices.Length; index++)
        {
            writer.Write(start + (uint)index * 20);
        }
        foreach (var index in logicalIndices)
        {
            writer.Write(0u); writer.Write(0u); writer.Write(0u); writer.Write(index);
            writer.Write((ushort)2); writer.Write((ushort)2);
        }
        return stream.ToArray();
    }

    /// <summary>Writes conventional A8R8G8B8 DDS masks and two independent authored mip levels.</summary>
    /// <param name="color">The top mip's exact pixel value.</param>
    /// <returns>A complete two-level DDS with distinguishable lower-mip pixels.</returns>
    private static byte[] ArgbDds(Rgba32 color)
    {
        var bytes = new byte[148];
        "DDS "u8.CopyTo(bytes);
        Write(4, 124); Write(8, 0x2100f); Write(12, 2); Write(16, 2); Write(20, 8); Write(28, 2);
        Write(76, 32); Write(80, 0x41); Write(88, 32); Write(92, 0xff0000);
        Write(96, 0xff00); Write(100, 0xff); Write(104, 0xff000000); Write(108, 0x401008);
        for (var index = 128; index < 144; index += 4)
        {
            bytes[index] = color.B; bytes[index + 1] = color.G; bytes[index + 2] = color.R; bytes[index + 3] = color.A;
        }
        bytes[144] = 5; bytes[145] = 4; bytes[146] = 3; bytes[147] = 6;
        return bytes;
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}

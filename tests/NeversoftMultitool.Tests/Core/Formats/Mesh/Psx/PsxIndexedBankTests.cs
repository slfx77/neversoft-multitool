// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class PsxIndexedBankTests
{
    [Theory]
    [InlineData(ModelNativeDetail.Metadata)]
    [InlineData(ModelNativeDetail.Full)]
    public async Task PacketSlotsSelectTheAuthoredImageAndDepthMatchedPalette(ModelNativeDetail detail)
    {
        var bytes = Bank();
        using var stream = new MemoryStream(bytes);
        await using var folder = new FolderAssetSource(Path.GetTempPath());
        var item = new ModelSourceItem(folder, new AssetEntry(new AssetReference(folder.Id, "bank"), bytes.Length));
        await using var cache = new EmptyCache();
        var context = new ModelReadContext(item, stream, cache, detail, purpose: ModelReadPurpose.Inspection,
            companionResolver: (_, _, _) => throw new InvalidOperationException("All textures are embedded."));
        var result = new PsxModelSourceReader().Read(item, context, TestContext.Current.CancellationToken);
        var doc = result.Document;
        Assert.Equal(["tex_AABBCCDD", "tex_01020304"], doc.Images.Select(image => image.Name));
        Assert.Equal([1, 0], doc.Images.Select(image => image.Source!.PaletteIndex!.Value));
        Assert.Equal(["CLUT8", "CLUT4"], doc.Images.Select(image => image.Source!.Descriptor.PixelFormatCode));
        Assert.Equal([16, 256], doc.Palettes.Select(p => p.Entries.Count));
        Assert.All(doc.Images, image =>
        {
            Assert.Equal(0, image.ByteLength);
            Assert.Equal(detail == ModelNativeDetail.Full, image.Source!.Original is not null);
            if (image.Source.Original is { } original)
            {
                var location = image.Source.Location!;
                var record = bytes.AsSpan((int)location.ByteOffset!.Value, (int)location.ByteLength!.Value);
                Assert.Equal(record.ToArray(), original.CopyContent());
            }
        });
        Assert.Equal(SceneTextureFilter.Nearest, Assert.Single(doc.Samplers).MagFilter);
        var draws = Assert.Single(doc.Meshes).Primitives;
        Assert.Equal(3, draws.Count);
        Assert.Equal([1, 0, 1], draws.Select(draw => doc.Materials[draw.MaterialIndex!.Value].Texture!.Value.ImageIndex));
        Assert.Equal(draws[0].MaterialIndex, draws[2].MaterialIndex);
        Assert.All(draws, draw => Assert.Equal("psx.points", draw.PointIndices!.SourceDomainId));
        Assert.Equal(1, draws.SelectMany(draw => draw.Attributes).Count(attribute => attribute.Semantic == "nmt.psx.point"));
        Assert.Equal([0, 1, 3, 2], draws[0].Faces!.CornerIndices.Select(i => draws[0].PointIndices!.Values[i]));
        Assert.Equal(new Vector2(3.5f / 4, 1.5f / 2), draws[0].Vertices[0].TexCoord);
        Assert.Equal(new Vector2(3.5f / 8, 1.5f / 2), draws[1].Vertices[0].TexCoord);
        Assert.Equal(1.5f, draws[0].Vertices[0].Color.X);
        var uv = Assert.Single(draws[0].Attributes, a => a.Semantic == "nmt.psx.packetUv");
        Assert.Equal(new byte[] { 3, 1, 0, 1, 1, 0, 2, 0 }, uv.CopyContent());
    }

    [Fact]
    public void ATextureNameSlotOutsideTheTableIsRejected()
    {
        var bytes = Bank();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(FirstFace + 16), 2);
        Assert.Throws<InvalidDataException>(() => ReadLayout(bytes));
    }

    [Fact]
    public void AShortPhysicalImageCannotReadPastItsBank()
    {
        var bytes = Bank();
        Assert.Throws<InvalidDataException>(() => ReadLayout(bytes[..^1]));
    }

    [Fact]
    public void ABlendedPacketStillRequiresANativeBlendInterpretation()
    {
        var bytes = Bank();
        bytes[FirstFace] |= (byte)PsxFaceFlags.SemiTransparent;
        Assert.Throws<NotSupportedException>(() => ReadLayout(bytes));
    }

    private const int FirstFace = 124;

    private static void ReadLayout(byte[] bytes) =>
        PsxStaticBankLayout.Read(bytes, TestContext.Current.CancellationToken);

    private static byte[] Bank()
    {
        var quad = PsxModelSourceReaderTests.FlatQuad();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(quad, 0, FirstFace);
        foreach (var nameSlot in new uint[] { 0, 1, 0 })
        {
            writer.Write((ushort)3);
            writer.Write((ushort)28);
            writer.Write(new byte[] { 0, 1, 2, 3, 192, 128, 64, 0x2C });
            writer.Write(0u);
            writer.Write(nameSlot);
            writer.Write(new byte[] { 3, 1, 0, 1, 1, 0, 2, 0 });
        }
        var metadata = (uint)stream.Position;
        writer.Write(uint.MaxValue);
        writer.Write(0x12345678u);
        writer.Write(2u);
        writer.Write(0x01020304u);
        writer.Write(0xAABBCCDDu);
        foreach (var colors in new[] { 16, 256 })
        {
            writer.Write(1u);
            writer.Write(42u); // Same CLUT ID at both depths. Each image must select the matching depth.
            for (var c = 0; c < colors; c++) writer.Write((ushort)c);
        }
        writer.Write(2u);
        var firstImage = (uint)stream.Position + 8;
        writer.Write(firstImage);
        writer.Write(firstImage + 20 + 16);
        Image(256, 1, 8, 16);
        Image(16, 0, 4, 4);
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), metadata);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(62), 3); // Three packets in the first mesh.
        return bytes;

        void Image(uint colors, uint slot, ushort width, int payload)
        {
            writer.Write(0u);
            writer.Write(colors);
            writer.Write(42u);
            writer.Write(slot);
            writer.Write(width);
            writer.Write((ushort)2);
            writer.Write(new byte[payload]);
        }
    }

    private sealed class EmptyCache : IModelReadCacheScope
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

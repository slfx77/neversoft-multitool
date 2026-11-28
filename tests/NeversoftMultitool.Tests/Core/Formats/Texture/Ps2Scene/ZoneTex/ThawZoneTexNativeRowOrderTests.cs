// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ps2Scene.ZoneTex;

public sealed class ThawZoneTexNativeRowOrderTests(TestPaths paths)
{
    [Theory]
    [InlineData(Ps2GsVram.PSMCT32)]
    [InlineData(Ps2GsVram.PSMCT16)]
    [InlineData(Ps2GsVram.PSMT8)]
    [InlineData(Ps2GsVram.PSMT4)]
    public void GsBaseAndStoredMipBeginAtTransferRowZeroWhileExportKeepsItsOrientation(uint format)
    {
        var tex0 = ((ulong)format << 20) | (2UL << 26) | (2UL << 30);
        var paletteBytes = format switch { Ps2GsVram.PSMT4 => 64, Ps2GsVram.PSMT8 => 1024, _ => 0 };
        var bits = Ps2TexPixelDecoder.GetBitsPerPixel(format);
        var baseBytes = 16 * bits / 8;
        var mipBytes = 4 * bits / 8;
        const int dataBase = 0x70;
        var data = new byte[dataBase + paletteBytes + baseBytes + mipBytes];
        // One owner record followed by its DMA header and relocated pixel/palette area.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x50);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), dataBase);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x50), 0x10000006);
        data[0x60] = 1;
        data[0x68] = 0x0E;
        if (paletteBytes != 0)
        {
            data[dataBase + 4] = 248;
            data[dataBase + 10] = 248;
        }
        var pixels = dataBase + paletteBytes;
        WriteLevel(pixels, 4, startsRed: true);
        WriteLevel(pixels + baseBytes, 2, startsRed: false);
        var entry = new ThawZoneTexFile.ZoneTexHeaderEntry(1, tex0, (uint)(baseBytes + mipBytes), 0,
            (uint)paletteBytes, 0, MipLevelCount: 1, BasePixelBytes: (uint)baseBytes, CumulativeOffset: (uint)paletteBytes);
        var native = new ZoneTextureNativeCatalog();
        native.Add(data, [entry], 0, "zone", "member");
        var resolution = new Ps2GeomTextureResolution(1, "same_source_exact", "zone", "member") { NativeRecord = (0, 0) };
        var image = native.Resolve(resolution, 0);
        Assert.NotNull(image);
        Assert.Equal(248, image.Rgba[0]);
        Assert.Equal(248, image.Rgba[^2]);
        var mip = Assert.Single(image.Mipmaps);
        Assert.Equal(248, mip.Rgba[2]);
        Assert.Equal(248, mip.Rgba[^4]);
        var portable = ThawZoneTexOwnerBlobDecoder.DecodeRecord(data, entry, 0, 0x50, dataBase, 0x50);
        Assert.NotNull(portable?.Pixels);
        Assert.Equal(248, portable.Pixels[2]);
        Assert.Equal(248, portable.Pixels[^4]);

        void WriteLevel(int offset, int size, bool startsRed)
        {
            for (var pixel = 0; pixel < size * size; pixel++)
            {
                var inFirstHalf = pixel < size * size / 2;
                var red = inFirstHalf == startsRed;
                switch (format)
                {
                    case Ps2GsVram.PSMCT32:
                        data[offset + pixel * 4 + (red ? 0 : 2)] = 248;
                        break;
                    case Ps2GsVram.PSMCT16:
                        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + pixel * 2), red ? (ushort)31 : (ushort)0x7C00);
                        break;
                    case Ps2GsVram.PSMT8:
                        data[offset + pixel] = red ? (byte)1 : (byte)2;
                        break;
                    case Ps2GsVram.PSMT4:
                        data[offset + pixel / 2] |= (byte)((red ? 1 : 2) << ((pixel & 1) * 4));
                        break;
                }
            }
        }
    }

    [CorpusFact]
    public void SantaMonicaRoofMaskMatchesTheTwoOriginalGsTransfers()
    {
        const string game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        var path = paths.FindSampleFile(game, "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "Original Santa Monica PAK unavailable.");
        using var pak = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(pak);
        var member = pak.FindByPath("0009F3B0.tex");
        Assert.NotNull(member);
        var data = pak.ReadEntry(member);
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var entry = Assert.Single(entries, record => record.Checksum == 0x800E8F9F);
        Assert.Equal(0x2007EBA4CD40BAD0UL, entry.Tex0);
        Assert.Equal(0u, entry.MipLevelCount);
        Assert.True(ThawZoneTexOwnerBlobDecoder.TryFindOwnerBlobHeader(data, out var header, out _, out _,
            out var baseA, out var baseB, out var dma));
        var imageTag = checked(header + baseA + (int)entry.UploadOffset);
        var vram = new Ps2GsVram();
        // Consecutive CLUT and pixel DMA packets in this retail record. Validate both GS
        // destinations and transfer directions before replaying the relocated source bytes.
        Replay(imageTag - 0x80, entry.DataOffset, entry.PaletteBytes, 0x3F5D, 1, Ps2GsVram.PSMCT32, 8, 2);
        Replay(imageTag, entry.CumulativeOffset, entry.DataSize, 0x3AD0, 2, Ps2GsVram.PSMT4, 8, 8);
        var expected = ThawZoneTexVramSupport.DecodeFromTex0(vram, entry.Tex0, flipVertical: false,
            fixAllZeroAlpha: false, rawGsAlpha: true);
        Assert.NotNull(expected);
        Assert.Equal(255, expected[0]);
        Assert.Equal(0, expected[3]);
        Assert.Equal(0, expected[^4]);
        Assert.Equal(128, expected[^1]);
        var actual = ThawZoneTexOwnerBlobDecoder.DecodeRecord(data, entry, header, baseA, baseB, dma, nativeTexa: 0);
        Assert.Equal(expected, actual?.Pixels);

        void Replay(int image, uint source, uint length, uint page, uint stride, uint psm, int width, int height)
        {
            var control = image - 0x40;
            var blit = ((ulong)psm << 56) | ((ulong)stride << 48) | ((ulong)page << 32);
            Assert.Equal(blit, Read(control));
            Assert.Equal(0x50UL, Read(control + 8));
            Assert.Equal(0UL, Read(control + 0x10)); // TRXPOS (0,0), forward.
            Assert.Equal(0x51UL, Read(control + 0x18));
            Assert.Equal(((ulong)height << 32) | (uint)width, Read(control + 0x20));
            Assert.Equal(0x52UL, Read(control + 0x28));
            Assert.Equal(0UL, Read(control + 0x30)); // TRXDIR host to local.
            Assert.Equal(0x53UL, Read(control + 0x38));
            Assert.Equal((ulong)(length / 16), Read(image) & 0x7FFF);
            Assert.Equal(source, (uint)(Read(image + 0x10) >> 32) & 0x00FFFFF0u);
            vram.WriteRect(page, stride, psm, width, height, data.AsSpan(checked(header + baseB + (int)source), (int)length));
        }

        ulong Read(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
    }
}

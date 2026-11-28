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
        var exponent = format == Ps2GsVram.PSMT8 ? 4 : 2;
        var size = 1 << exponent;
        var tex0 = ((ulong)format << 20) | ((ulong)exponent << 26) | ((ulong)exponent << 30);
        var paletteBytes = format switch { Ps2GsVram.PSMT4 => 64, Ps2GsVram.PSMT8 => 1024, _ => 0 };
        var bits = Ps2TexPixelDecoder.GetBitsPerPixel(format);
        var baseBytes = size * size * bits / 8;
        var mipBytes = baseBytes / 4;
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
            // PSMT8 CSM1 exchanges index blocks 8 and 16 in the physical CLUT.
            var redSlot = format == Ps2GsVram.PSMT8 ? 16 : 1;
            var blueSlot = format == Ps2GsVram.PSMT8 ? 8 : 2;
            data[dataBase + redSlot * 4] = 248;
            data[dataBase + redSlot * 4 + 3] = 128;
            data[dataBase + blueSlot * 4 + 2] = 248;
            data[dataBase + blueSlot * 4 + 3] = 128;
        }
        var pixels = dataBase + paletteBytes;
        WriteLevel(pixels, size, startsRed: true);
        WriteLevel(pixels + baseBytes, size / 2, startsRed: false);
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

        void WriteLevel(int offset, int width, bool startsRed)
        {
            for (var pixel = 0; pixel < width * width; pixel++)
            {
                var inFirstHalf = pixel < width * width / 2;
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
                        data[offset + pixel] = red ? (byte)8 : (byte)16;
                        break;
                    case Ps2GsVram.PSMT4:
                        data[offset + pixel / 2] |= (byte)((red ? 1 : 2) << ((pixel & 1) * 4));
                        break;
                }
            }
            if (format == Ps2GsVram.PSMT8 && width == 16)
            {
                // Retail uploads 16×16 indexed texels through an 8×8 CT32 transfer.
                // Use the independent GS address model to construct that transfer payload.
                var vram = new Ps2GsVram();
                vram.WriteRect(0, 2, Ps2GsVram.PSMT8, width, width, data.AsSpan(offset, width * width));
                vram.ReadRectPSMCT32(0, 1, width / 2, width / 2).CopyTo(data, offset);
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
        Replay(vram, data, header + baseB, imageTag - 0x80, entry.DataOffset, entry.PaletteBytes,
            0x3F5D, 1, Ps2GsVram.PSMCT32, 8, 2);
        Replay(vram, data, header + baseB, imageTag, entry.CumulativeOffset, entry.DataSize,
            0x3AD0, 2, Ps2GsVram.PSMT4, 8, 8);
        var expected = ThawZoneTexVramSupport.DecodeFromTex0(vram, entry.Tex0, flipVertical: false,
            fixAllZeroAlpha: false, rawGsAlpha: true);
        Assert.NotNull(expected);
        Assert.Equal(255, expected[0]);
        Assert.Equal(0, expected[3]);
        Assert.Equal(0, expected[^4]);
        Assert.Equal(128, expected[^1]);
        var actual = ThawZoneTexOwnerBlobDecoder.DecodeRecord(data, entry, header, baseA, baseB, dma, nativeTexa: 0);
        Assert.Equal(expected, actual?.Pixels);
    }

    [CorpusFact]
    public void OriginalPsmt8MipChainMatchesEveryGsTransferIncludingItsDirectEightByEightMip()
    {
        const string game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        var path = paths.FindSampleFile(game, "z_at.pak.ps2");
        Assert.SkipWhen(path is null, "Original z_at PAK unavailable.");
        using var pak = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(pak);
        var member = pak.FindByPath("00099D30.tex");
        Assert.NotNull(member);
        var data = pak.ReadEntry(member);
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var entry = Assert.Single(entries, record => record.Checksum == 0x0036D806);
        Assert.True(ThawZoneTexOwnerBlobDecoder.TryFindOwnerBlobHeader(data, out var header, out _, out _,
            out var baseA, out var baseB, out _));
        Assert.Equal(0x2006B1855530AD40UL, entry.Tex0);
        var native = new ZoneTextureNativeCatalog();
        native.Add(data, entries, 0, "z_at.pak.ps2", member.Name);
        var resolution = new Ps2GeomTextureResolution(entry.Checksum, "same_source_exact", "z_at.pak.ps2", member.Name)
        {
            NativeRecord = (0, entries.IndexOf(entry))
        };
        var texture = native.Resolve(resolution, 0);
        Assert.NotNull(texture);
        Assert.Equal(2, texture.Mipmaps.Count);
        var image = checked(header + baseA + (int)entry.UploadOffset);
        var vram = new Ps2GsVram();
        Replay(vram, data, header + baseB, image - 0x80, entry.DataOffset, 1024, 0x358C, 1, Ps2GsVram.PSMCT32, 16, 16);
        uint[] pages = [0x2D40, 0x2D70, 0x2D80];
        var source = entry.CumulativeOffset;
        for (var level = 0; level <= 2; level++)
        {
            var width = 32 >> level;
            var direct = level == 2;
            var transferWidth = direct ? width : width / 2;
            var length = (uint)(width * width);
            Replay(vram, data, header + baseB, image + 0x80 * level, source, length, pages[level],
                direct ? 2u : 1u, direct ? Ps2GsVram.PSMT8 : Ps2GsVram.PSMCT32, transferWidth, transferWidth);
            var exponent = (ulong)(5 - level);
            var tex0 = (entry.Tex0 & ~(0x3FFFUL | (0xFFUL << 26))) | pages[level] | (exponent << 26) | (exponent << 30);
            var expected = ThawZoneTexVramSupport.DecodeFromTex0(vram, tex0, flipVertical: false,
                fixAllZeroAlpha: false, rawGsAlpha: true);
            Assert.NotNull(expected);
            Assert.Equal(expected, level == 0 ? texture.Rgba : texture.Mipmaps[level - 1].Rgba);
            source += length;
        }
    }

    [CorpusFact]
    public void StorySelectUsesItsDirect512SquareUploadDespiteBeingEligibleForConversion()
    {
        const string game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        var path = paths.FindSampleFile(game, "z_storyselect.pak.ps2");
        Assert.SkipWhen(path is null, "Original story select PAK unavailable.");
        using var pak = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(pak);
        var member = pak.FindByPath("00000470.tex");
        Assert.NotNull(member);
        var data = pak.ReadEntry(member);
        var entries = ThawZoneTexFile.ParseHeaderEntries(data);
        var entry = Assert.Single(entries, record => record.Checksum == 0x429EDC96);
        Assert.True(ThawZoneTexOwnerBlobDecoder.TryFindOwnerBlobHeader(data, out var header, out _, out _,
            out var baseA, out var baseB, out var dma));
        Assert.True(Ps2TexSwizzle.CanConv8To32(512, 512));
        var image = checked(header + baseA + (int)entry.UploadOffset);
        var vram = new Ps2GsVram();
        Replay(vram, data, header + baseB, image - 0x80, entry.DataOffset, 512, 0x359C, 1, Ps2GsVram.PSMCT16, 16, 16);
        Replay(vram, data, header + baseB, image, entry.CumulativeOffset, 512 * 512,
            0x2DC0, 8, Ps2GsVram.PSMT8, 512, 512);
        const ulong texa = 0x8000000000;
        Assert.Equal(0x2016B38665322DC0UL, entry.Tex0);
        var clut = ThawZoneTexVramSupport.FetchClut(vram, Ps2GsVram.PSMT8, 0x359C, Ps2GsVram.PSMCT16, 0);
        Assert.NotNull(clut);
        var indices = vram.ReadTexturePSMT8(0x2DC0, 8, 512, 512);
        var expected = new byte[indices.Length * 4];
        for (var pixel = 0; pixel < indices.Length; pixel++)
        {
            // In native RGB5551 the five authored bits occupy the high five channel bits.
            var word = BinaryPrimitives.ReadUInt16LittleEndian(clut.AsSpan(indices[pixel] * 2));
            expected[pixel * 4] = (byte)((word & 31) << 3);
            expected[pixel * 4 + 1] = (byte)(((word >> 5) & 31) << 3);
            expected[pixel * 4 + 2] = (byte)(((word >> 10) & 31) << 3);
            expected[pixel * 4 + 3] = (word & 0x8000) == 0 ? (byte)0 : (byte)128;
        }
        var actual = ThawZoneTexOwnerBlobDecoder.DecodeRecord(data, entry, header, baseA, baseB, dma, texa);
        Assert.Equal(expected, actual?.Pixels);
    }

    private static void Replay(Ps2GsVram vram, byte[] data, int sourceBase, int image, uint source, uint length,
        uint page, uint stride, uint psm, int width, int height)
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
        vram.WriteRect(page, stride, psm, width, height, data.AsSpan(checked(sourceBase + (int)source), (int)length));
        ulong Read(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
    }
}

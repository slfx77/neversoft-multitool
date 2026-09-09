using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspGeMeshTextureTests(TestPaths paths)
{
    private static readonly string[] ExpectedTextureHashes =
    [
        "C421D9100A0E78AC5F5DD523806A6975F67842A0D6C32997B36578B24FF073E2",
        "BD795C13860329CDAE57DCB88B8B9AE8E2E5DA748860030B7878A43AB3FC5655",
        "D2F76B41C418D6A1203EBB0E2D3F3417B52271A0817167345A4FE6DC218D8807",
        "6EF0B996E329E2EC71FD2452E2264A2CD276DD39C75614EC1E250B2B59C10274"
    ];
    private static readonly string[] ModelExtensions = [".skin.psp", ".mdl.psp", ".geom.psp", ".skin", ".mdl"];

    private const string Remix = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string P8Final = "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";
    private const string P8Rev1 = "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)";
    private const int TextureOffset = 0x80;
    private const uint FirstPalette = 0x20;
    private const uint SecondPalette = 0x420;

    [Theory]
    [InlineData(4, 64, 16, 64)]
    [InlineData(5, 32, 16, 48)] // padded buffer width is not the visible width
    [InlineData(4, 8, 4, 32)] // genuine one-tile-wide partial base
    public void EmbeddedIndexedPixels_UseBlobRelativeAddressesFixedTilesAndRawRgba(
        int format, int width, int height, int pitch)
    {
        var fixture = Build(format, width, height, pitch, 1);
        Assert.True(PspGeMeshFile.TryInspect(fixture.Data, out _, out _));
        var mesh = PspGeMeshFile.Parse(fixture.Data);
        var texture = Assert.Single(mesh.Textures);
        Assert.Equal(format, texture.PixelFormat);
        Assert.Equal(width, texture.Width);
        Assert.Equal(height, texture.Height);
        Assert.Equal(1, texture.MipCount);
        Assert.Equal(fixture.ExpectedRgba, texture.Rgba);
        Assert.Same(texture.Rgba, Assert.Single(texture.MipLevels).Rgba);
        var material = Assert.Single(mesh.Scene.Materials);
        Assert.Equal(texture.Checksum, Assert.Single(material.Passes).TextureChecksum);
        Assert.Null(mesh.ResolveTexture(0));
        var png = mesh.ResolveTexture(texture.Checksum);
        Assert.NotNull(png);
        Assert.Same(png, mesh.ResolveTexture(texture.Checksum));
        Assert.Same(png, texture.MipLevels[0].GetPngBytes());
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        // Distinguish RGBA from BGRA, full PSP alpha from PS2 half-range alpha,
        // and the native linear palette from a PS2 8/16-entry CLUT permutation.
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                Assert.Equal(new Rgba32(fixture.ExpectedRgba[offset], fixture.ExpectedRgba[offset + 1],
                    fixture.ExpectedRgba[offset + 2], fixture.ExpectedRgba[offset + 3]), image[x, y]);
            }
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void AuthoredMipPixels_AreRetainedRatherThanGeneratedFromBase(int format)
    {
        var fixture = Build(format, 64, 32, 64, 4);
        // Give each authored level a different constant palette index. Any
        // downsampling of mip zero would incorrectly keep index 1 throughout.
        for (var mip = 0; mip < 4; mip++)
        {
            var width = 64 >> mip;
            var height = 32 >> mip;
            var pitch = Math.Max(width, format == 4 ? 32 : 16);
            var rowBytes = pitch * (format == 4 ? 4 : 8) / 8;
            var index = mip * 3 + 1;
            var packed = checked((byte)(format == 4 ? index | (index << 4) : index));
            for (var y = 0; y < height; y++)
            {
                for (var xByte = 0; xByte < (width * (format == 4 ? 4 : 8) + 7) / 8; xByte++)
                {
                    fixture.Data[TextureOffset + fixture.MipPointers[mip] + GeOffset(xByte, y, rowBytes)] = packed;
                }
            }
        }

        var texture = Assert.Single(PspGeMeshFile.Parse(fixture.Data).Textures);
        Assert.Equal(4, texture.MipLevels.Count);
        Assert.False(texture.MipLevels is PspGeMeshTextureMip[]);
        Assert.True(((IList<PspGeMeshTextureMip>)texture.MipLevels).IsReadOnly);
        for (var mip = 0; mip < texture.MipCount; mip++)
        {
            var level = texture.MipLevels[mip];
            Assert.Equal((64 >> mip, 32 >> mip), (level.Width, level.Height));
            Assert.NotNull(level.Rgba);
            Assert.Equal(level.Width * level.Height * 4, level.Rgba.Length);
            var index = mip * 3 + 1;
            var expected = new Rgba32((byte)(index * 5), (byte)(255 - index),
                (byte)(index ^ 0x55), (byte)(index * 17));
            var png = level.GetPngBytes();
            Assert.Same(png, level.GetPngBytes());
            using var image = Image.Load<Rgba32>(png);
            Assert.Equal((level.Width, level.Height), (image.Width, image.Height));
            for (var y = 0; y < level.Height; y++)
            {
                for (var x = 0; x < level.Width; x++)
                {
                    var offset = (y * level.Width + x) * 4;
                    Assert.Equal(expected, new Rgba32(level.Rgba[offset], level.Rgba[offset + 1],
                        level.Rgba[offset + 2], level.Rgba[offset + 3]));
                    Assert.Equal(expected, image[x, y]);
                }
            }
        }
    }

    [Fact]
    public void InspectionKeepsMipDescriptorsWithoutRetainingPixelsOrPngs()
    {
        var fixture = Build(5, 64, 8, 64, 4);
        var texture = Assert.Single(InspectTextures(fixture.Data));
        Assert.Equal(4, texture.MipCount);
        Assert.Null(texture.Rgba);
        Assert.Throws<InvalidOperationException>(texture.GetPngBytes);
        for (var mip = 0; mip < texture.MipCount; mip++)
        {
            var level = texture.MipLevels[mip];
            Assert.Equal((64 >> mip, Math.Max(1, 8 >> mip)), (level.Width, level.Height));
            Assert.Null(level.Rgba);
            Assert.Throws<InvalidOperationException>(level.GetPngBytes);
        }

        // The no-pixel route still samples lower mip addresses and rejects an
        // out-of-bank index; retaining no images must not weaken validation.
        fixture.Data[TextureOffset + fixture.MipPointers[1] + 191] = 255;
        Assert.Throws<InvalidDataException>(() => InspectTextures(fixture.Data));
    }

    [Fact]
    public void RepeatedTerminalOnePixelLevels_RetainEveryNativeSlot()
    {
        // The GE parser permits saturated dimensions through all eight slots.
        // WebGL's complete-chain limit is not a reason to discard source data.
        var texture = Assert.Single(PspGeMeshFile.Parse(Build(4, 1, 1, 32, 8).Data).Textures);
        Assert.Equal(8, texture.MipCount);
        for (var mip = 0; mip < texture.MipCount; mip++)
        {
            var level = texture.MipLevels[mip];
            Assert.Equal((1, 1), (level.Width, level.Height));
            Assert.Equal(new[]
            {
                (byte)(mip * 5), (byte)(255 - mip),
                (byte)(mip ^ 0x55), (byte)(mip * 17)
            }, level.Rgba);
        }
    }

    [Fact]
    public void WrappedPayloadAndRelocatedHighAddressFields_DoNotChangePixelOwnership()
    {
        var fixture = Build(5, 32, 16, 32, 1);
        SetCommand(fixture.Data, 0xA8, 0xAB0020);
        SetCommand(fixture.Data, 0xB1, 0xF);
        var wrapped = new byte[0xC0 + fixture.Data.Length + 12];
        fixture.Data.CopyTo(wrapped, 0xC0);
        var mesh = PspGeMeshFile.Parse(wrapped);
        Assert.Equal(0xC0, mesh.Summary.PayloadOffset);
        Assert.Equal(fixture.ExpectedRgba, Assert.Single(mesh.Textures).Rgba);
    }

    [Theory]
    [InlineData(5, 32, 16, 32, 33u)]
    [InlineData(4, 64, 16, 64, 65u)]
    [InlineData(4, 8, 4, 32, 0u)]
    [InlineData(5, 8, 8, 16, 0u)]
    public void HardwareBufferWidth_DownAlignsUnusedBitsAndUsesOneTileMinimum(
        int format, int width, int height, int encodedPitch, uint registerWidth)
    {
        // PPSSPP GPU/Common/TextureDecoder.cpp GetTextureBufw: T4 masks out
        // the low5 texel bits, T8 the low4, with a minimum of16 BYTEs. The
        // native loader preserves the low11 register bits; it does not round up.
        var fixture = Build(format, width, height, encodedPitch, 1);
        SetCommand(fixture.Data, 0xA8, registerWidth);
        Assert.True(PspGeMeshFile.TryInspect(fixture.Data, out _, out _));
        Assert.Equal(fixture.ExpectedRgba, Assert.Single(PspGeMeshFile.Parse(fixture.Data).Textures).Rgba);
    }

    [Theory]
    [InlineData(4, 64, 63u)]
    [InlineData(5, 32, 31u)]
    public void EffectiveBufferWidthSmallerThanImage_IsNotRepairedByRoundingUp(
        int format, int width, uint registerWidth)
    {
        var fixture = Build(format, width, 16, width, 1);
        SetCommand(fixture.Data, 0xA8, registerWidth);
        AssertInvalid(fixture.Data);
    }

    [Fact]
    public void LoadClut_LatchesAddressAtLoadAndRepeatingTheSameCountLoadsAgain()
    {
        var fixture = Build(4, 32, 8, 32, 1,
            [Command(0xB0, SecondPalette)], // no LOAD: first draw must use the first palette
            [Command(0xC4, 2)], // same count, but a real second load
            [Command(0xB0, FirstPalette), Command(0xC4, 2)]);
        var mesh = PspGeMeshFile.Parse(fixture.Data);
        Assert.Equal(2, mesh.Textures.Count);
        Assert.Equal(fixture.ExpectedRgba, mesh.Textures[0].Rgba);
        var second = fixture.ExpectedRgba.ToArray();
        for (var index = 0; index < second.Length; index += 4)
        {
            second[index] ^= 0x80;
        }

        Assert.Equal(second, mesh.Textures[1].Rgba);
        var draws = Assert.Single(mesh.Scene.Sectors).Meshes;
        Assert.Equal(3, draws.Length);
        Assert.Equal(draws[0].MaterialChecksum, draws[2].MaterialChecksum);
        Assert.NotEqual(draws[0].MaterialChecksum, draws[1].MaterialChecksum);
    }

    [Theory]
    [InlineData(0xFFFFF0u)] // aligned, but outside the owned texture blob
    [InlineData(FirstPalette + 1)]
    public void InvalidLoadClut_IsNotErasedByAValidReloadBeforeTheFirstDraw(uint invalidPointer)
    {
        var fixture = Build(4, 32, 8, 32, 1,
        [
            Command(0xB0, invalidPointer), Command(0xC4, 2),
            Command(0xB0, FirstPalette), Command(0xC4, 2)
        ]);
        // Each C4 executes a read. The final valid bank cannot make the earlier
        // invalid action safe, even though no PRIM references that earlier bank.
        AssertInvalid(fixture.Data);
    }

    [Theory]
    [InlineData(0xFFFFF0u)]
    [InlineData(FirstPalette + 1)]
    public void InvalidLoadClut_StillRejectsWhenTexturingIsDisabled(uint invalidPointer)
    {
        var fixture = Build(4, 32, 8, 32, 1,
            [Command(0x1E, 0), Command(0xB0, invalidPointer), Command(0xC4, 2)]);
        // No texture-enabled draw follows this load; draw-time validation alone
        // would never inspect the action's memory range or alignment.
        AssertInvalid(fixture.Data);
    }

    [Fact]
    public void LoadClutWithoutAnAddress_RejectsEvenWithoutTexturedDraws()
    {
        var fixture = Build(4, 32, 8, 32, 1);
        SetCommand(fixture.Data, 0x1E, 0);
        RemoveCommand(fixture.Data, 0xB0);
        AssertInvalid(fixture.Data);
    }

    [Fact]
    public void DrawGroupEnd_PreservesTextureButMaterialStateAndDisableRemainDistinct()
    {
        var fixture = Build(4, 32, 8, 32, 1, [],
            [Command(0xC7, 0x101), Command(0x21, 1), Command(0xDB, 0xFF8007)],
            [Command(0x1E, 0)]);
        var mesh = PspGeMeshFile.Parse(fixture.Data);
        Assert.Single(mesh.Textures);
        Assert.Equal(3, mesh.Scene.Materials.Length);
        var first = mesh.Scene.Materials[0];
        var second = mesh.Scene.Materials[1];
        Assert.Equal(Assert.Single(first.Passes).TextureChecksum, Assert.Single(second.Passes).TextureChecksum);
        Assert.Equal(3u, second.Passes[0].UAddressing);
        Assert.Equal(3u, second.Passes[0].VAddressing);
        Assert.NotNull(second.PspGe);
        Assert.Equal(1u, second.PspGe.AlphaBlendEnable);
        Assert.Equal(1u, second.PspGe.AlphaTestEnable);
        Assert.Equal(0xFF8007u, second.PspGe.AlphaTest);
        Assert.Equal(0x10100u, second.PspGe.TextureFunction);
        Assert.Empty(mesh.Scene.Materials[2].Passes);
        Assert.Equal(0u, mesh.Scene.Materials[2].PspGe!.TextureEnable);
    }

    [Fact]
    public void ShortWideMip_UsesFullGeTileAddressAndValidatesItsActualLastPixel()
    {
        var fixture = Build(5, 64, 8, 64, 4);
        // Mip1 is 32x4, stride32. Its last logical pixel is at offset191,
        // NOT127: a short final tile row does not compact subsequent X tiles.
        Assert.Equal(191, GeOffset(31, 3, 32));
        fixture.Data[TextureOffset + fixture.MipPointers[1] + 191] = 17;
        var texture = Assert.Single(PspGeMeshFile.Parse(fixture.Data).Textures);
        Assert.Equal(4, texture.MipCount);
        var mip = texture.MipLevels[1];
        Assert.Equal((32, 4), (mip.Width, mip.Height));
        Assert.NotNull(mip.Rgba);
        Assert.Equal(new byte[] { 85, 238, 68, 33 }, mip.Rgba.AsSpan((3 * 32 + 31) * 4, 4).ToArray());
        using var image = Image.Load<Rgba32>(mip.GetPngBytes());
        Assert.Equal(new Rgba32(85, 238, 68, 33), image[31, 3]);
        fixture.Data[TextureOffset + fixture.MipPointers[1] + 191] = 255;
        AssertInvalid(fixture.Data); // this is beyond the loaded 64-entry CLUT
    }

    [Theory]
    [InlineData("missingFormat")]
    [InlineData("missingMode")]
    [InlineData("missingImage")]
    [InlineData("missingPitch")]
    [InlineData("missingSize")]
    [InlineData("missingPalette")]
    [InlineData("missingLoad")]
    [InlineData("unsupportedFormat")]
    [InlineData("unsupportedMode")]
    [InlineData("unsupportedClut")]
    [InlineData("paletteOutside")]
    [InlineData("paletteMisaligned")]
    [InlineData("imageOutside")]
    [InlineData("pitchTooSmall")]
    [InlineData("oversizedDimensions")]
    [InlineData("wrongMipSize")]
    [InlineData("missingMip")]
    [InlineData("pixelOutsidePalette")]
    [InlineData("alreadyRelocated")]
    public void InvalidOrUnprovenTextureState_IsRejectedByInspectionAndParsing(string mutation)
    {
        var fixture = Build(5, 32, 16, 32, 3);
        switch (mutation)
        {
            case "missingFormat": RemoveCommand(fixture.Data, 0xC3); break;
            case "missingMode": RemoveCommand(fixture.Data, 0xC2); break;
            case "missingImage": RemoveCommand(fixture.Data, 0xA0); break;
            case "missingPitch": RemoveCommand(fixture.Data, 0xA8); break;
            case "missingSize": RemoveCommand(fixture.Data, 0xB8); break;
            case "missingPalette": RemoveCommand(fixture.Data, 0xB0); break;
            case "missingLoad": RemoveCommand(fixture.Data, 0xC4); break;
            case "unsupportedFormat": SetCommand(fixture.Data, 0xC3, 3); break;
            case "unsupportedMode": SetCommand(fixture.Data, 0xC2, 0x20000); break;
            case "unsupportedClut": SetCommand(fixture.Data, 0xC5, 0xFF02); break;
            case "paletteOutside": SetCommand(fixture.Data, 0xB0, 0xFFFFF0); break;
            case "paletteMisaligned": SetCommand(fixture.Data, 0xB0, FirstPalette + 1); break;
            case "imageOutside": SetCommand(fixture.Data, 0xA0, 0xFFFFF0); break;
            case "pitchTooSmall": SetCommand(fixture.Data, 0xA8, 16); break;
            case "oversizedDimensions": SetCommand(fixture.Data, 0xB8, 0x040A); break;
            case "wrongMipSize": SetCommand(fixture.Data, 0xB9, 0x0405); break;
            case "missingMip": RemoveCommand(fixture.Data, 0xA1); break;
            case "pixelOutsidePalette": fixture.Data[TextureOffset + fixture.MipPointers[0]] = 64; break;
            case "alreadyRelocated": WriteU32(fixture.Data, 0x40, 2); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        AssertInvalid(fixture.Data);
    }

    [Theory]
    [InlineData(Remix, "models/arrow/arrow.mdl.psp", 32, 64,
        "CB7BCCE8F5A2E2846DF8F29570DFEE25AEF465AD4D7EA5F28BA7043C2564ADBE")]
    [InlineData(P8Final, "cutscenes/center_lechand01/psp/center_lechand01_main/center_lechand01_main.pak/00000860.mdl",
        32, 32,
        "C4FAAA3E36B71A7BB850143B173BC6F9CCE55B9338ECC7223E5720750EBE95DA")]
    [InlineData(P8Rev1, "cutscenes/center_lechand01/psp/center_lechand01_main/center_lechand01_main.pak/00000860.mdl",
        32, 32,
        "C4FAAA3E36B71A7BB850143B173BC6F9CCE55B9338ECC7223E5720750EBE95DA")]
    public void RealEmbeddedImage_MatchesIndependentRawAddressAndPaletteOracle(
        string build, string relative, int width, int height, string rgbaHash)
    {
        var mesh = PspGeMeshFile.Parse(File.ReadAllBytes(FixturePath(build, relative)));
        var texture = Assert.Single(mesh.Textures);
        Assert.Equal(4, texture.PixelFormat);
        Assert.Equal(4, texture.MipCount);
        Assert.Equal(width, texture.Width);
        Assert.Equal(height, texture.Height);
        Assert.NotNull(texture.Rgba);
        Assert.Equal(rgbaHash, Convert.ToHexString(SHA256.HashData(texture.Rgba)));
    }

    [Fact]
    public void RealBlimp_PreservesTheAuthoredShortWideMipRatherThanDecliningTheModel()
    {
        var bytes = File.ReadAllBytes(FixturePath(Remix, "models/veh/veh_blimp_shaba/veh_blimp_shaba.mdl.psp"));
        Assert.Equal("4DC1BB03D8C2CAE6BD31CEDFE5CFC80C9F34C939E92CEFF35339FCB30B187BD9",
            Convert.ToHexString(SHA256.HashData(bytes)));
        var mesh = PspGeMeshFile.Parse(bytes);
        var texture = Assert.Single(mesh.Textures, texture => texture is { PixelFormat: 5, Width: 64, Height: 8, MipCount: 4 });
        // Its actual mip 1 address is 0xB20. Fixed tiles span 192 bytes, not the
        // naive 128; the next authored mip begins at 0xBE0. All samples remain
        // inside the 3104-byte texture blob and the latched 64-entry CLUT.
        var payload = mesh.Summary.PayloadOffset;
        var textureBytes = checked((int)ReadU32(bytes, payload + 0x18));
        Assert.Equal(3104, textureBytes);
        Assert.True(0xB20 + GeOffset(31, 3, 32) < textureBytes);
        // Independent raw oracle: texture blob at +0x80, CLUT at blob+0x820
        // (256 bytes), image pointers 0x920/0xB20/0xBE0/0xC00, strides 64/32/16/16.
        // Hash the logical
        // RGBA images sampled from those literal source addresses, not a
        // generated mip pyramid or a compacted short-row unswizzle.
        Assert.Equal(ExpectedTextureHashes, texture.MipLevels.Select(level => Convert.ToHexString(SHA256.HashData(level.Rgba!))).ToArray());
    }

    [CorpusFact]
    public void AllThreePspBuilds_RetainEveryAcceptedPayloadAndDecodeAllEmbeddedImages()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var candidates = 0;
        var accepted = 0;
        var rejected = 0;
        var texturedFiles = 0;
        var textureCount = 0;
        var mipCount = 0;
        var t4 = 0;
        var t8 = 0;
        long primitives = 0;
        long decodedPixels = 0;
        var repeatedOnePixelChains = 0;
        foreach (var build in new[] { Remix, P8Final, P8Rev1 })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(paths.SampleBuildsDir!, build), "*",
                     SearchOption.AllDirectories).Where(IsCandidate))
            {
                candidates++;
                var bytes = File.ReadAllBytes(file);
                if (!PspGeMeshFile.ContainsMagic(bytes))
                {
                    rejected++;
                    Assert.False(PspGeMeshFile.TryInspect(bytes, out _, out _));
                    continue;
                }

                var mesh = PspGeMeshFile.Parse(bytes);
                accepted++;
                primitives += mesh.Summary.PrimitiveCount;
                if (mesh.Textures.Count != 0)
                {
                    texturedFiles++;
                }

                textureCount += mesh.Textures.Count;
                foreach (var texture in mesh.Textures)
                {
                    mipCount += texture.MipCount;
                    if (texture.PixelFormat == 4)
                    {
                        t4++;
                    }
                    else
                    {
                        Assert.Equal(5, texture.PixelFormat);
                        t8++;
                    }

                    Assert.NotNull(texture.Rgba);
                    Assert.Equal(texture.Width * texture.Height * 4, texture.Rgba.Length);
                    Assert.Equal(texture.MipCount, texture.MipLevels.Count);
                    Assert.Same(texture.Rgba, texture.MipLevels[0].Rgba);
                    var completeChainCount = BitOperations.Log2(
                        (uint)Math.Max(texture.Width, texture.Height)) + 1;
                    if (texture.MipCount > completeChainCount)
                    {
                        repeatedOnePixelChains++;
                    }

                    for (var mip = 0; mip < texture.MipLevels.Count; mip++)
                    {
                        var level = texture.MipLevels[mip];
                        Assert.Equal((Math.Max(1, texture.Width >> mip), Math.Max(1, texture.Height >> mip)),
                            (level.Width, level.Height));
                        Assert.NotNull(level.Rgba);
                        Assert.Equal(level.Width * level.Height * 4, level.Rgba.Length);
                        decodedPixels += (long)level.Width * level.Height;
                    }
                }

                var checksums = mesh.Textures.Select(texture => texture.Checksum).ToHashSet();
                Assert.All(mesh.Scene.Materials.SelectMany(material => material.Passes), pass =>
                    Assert.Contains(pass.TextureChecksum, checksums));
            }
        }

        Assert.Equal(10052, candidates);
        Assert.Equal(9509, accepted);
        Assert.Equal(543, rejected); // all have no native magic, not broken GE textures
        Assert.Equal(1023922, primitives);
        Assert.Equal(9328, texturedFiles);
        Assert.Equal(27703, textureCount);
        Assert.Equal(109729, mipCount);
        Assert.Equal(17217, t4);
        Assert.Equal(10486, t8);
        Assert.Equal(62492053, decodedPixels);
        Assert.Equal(0, repeatedOnePixelChains);
    }

    private static bool IsCandidate(string path)
    {
        return ModelExtensions
            .Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static List<PspGeMeshTexture> InspectTextures(byte[] bytes)
    {
        var blobLength = checked((int)ReadU32(bytes, 0x18));
        var materials = new PspGeMeshMaterials(false, blobLength);
        var blob = bytes.AsSpan(TextureOffset, blobLength);
        var list = checked((int)ReadU32(bytes, 0x2C));
        var listEnd = checked(list + (int)ReadU32(bytes, 0x30));
        for (var offset = list; offset < listEnd; offset += 4)
        {
            var word = ReadU32(bytes, offset);
            var command = (byte)(word >> 24);
            if (command == 4)
            {
                materials.Resolve(blob);
            }
            else
            {
                materials.Observe(command, word & 0xFFFFFF);
            }
        }

        return materials.Textures;
    }

    private string FixturePath(string build, string relative)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var file = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap",
            relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.SkipWhen(!File.Exists(file), "Physical PSP fixture unavailable");
        return file;
    }

    private static Fixture Build(int format, int width, int height, int pitch, int mipCount,
        params uint[][] beforeDraws)
    {
        if (beforeDraws.Length == 0)
        {
            beforeDraws = [[]];
        }

        var paletteEntries = format == 4 ? 16 : 64;
        var palette = new byte[paletteEntries * 4];
        for (var index = 0; index < paletteEntries; index++)
        {
            palette[index * 4] = (byte)(index * 5);
            palette[index * 4 + 1] = (byte)(255 - index);
            palette[index * 4 + 2] = (byte)(index ^ 0x55);
            palette[index * 4 + 3] = (byte)(index * 17);
        }

        var levels = new List<(int Pointer, int Width, int Height, int Pitch, byte[] Bytes)>();
        var pointer = 0x600;
        var expected = new byte[width * height * 4];
        for (var mip = 0; mip < mipCount; mip++)
        {
            var w = Math.Max(1, width >> mip);
            var h = Math.Max(1, height >> mip);
            var minimumPitch = format == 4 ? 32 : 16;
            var bufferWidth = mip == 0 ? pitch : Math.Max(w, minimumPitch);
            var rowBytes = bufferWidth * (format == 4 ? 4 : 8) / 8;
            var logicalRow = (w * (format == 4 ? 4 : 8) + 7) / 8;
            var bytes = new byte[Align16(Math.Max(rowBytes * h, GeOffset(logicalRow - 1, h - 1, rowBytes) + 1))];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var index = (x * 3 + y * 5 + mip) % paletteEntries;
                    var offset = GeOffset(format == 4 ? x / 2 : x, y, rowBytes);
                    bytes[offset] |= checked((byte)(format == 4 ? index << ((x & 1) * 4) : index));
                    if (mip == 0)
                    {
                        palette.AsSpan(index * 4, 4).CopyTo(expected.AsSpan((y * w + x) * 4, 4));
                    }
                }
            }

            levels.Add((pointer, w, h, bufferWidth, bytes));
            pointer += bytes.Length;
        }

        var commands = new List<uint>
        {
            Command(0x10, 0), Command(0x1D, 0), Command(0x1E, 1), Command(0x21, 0), Command(0x22, 1),
            Command(0xC9, 0x10100), Command(0xC6, 0x107), Command(0xC7, 0), Command(0xDB, 0xFF0207),
            Command(0xDF, 0x32), Command(0xB0, FirstPalette), Command(0xB1, 0), Command(0xC5, 0xFF03),
            Command(0xC4, checked((uint)paletteEntries / 8)), Command(0xC3, checked((uint)format)),
            Command(0xC2, checked((uint)(mipCount - 1) << 16) | 1), Command(0x12, 0x11A)
        };
        for (var mip = 0; mip < levels.Count; mip++)
        {
            var level = levels[mip];
            commands.Add(Command(0xA0 + mip, checked((uint)level.Pointer)));
            commands.Add(Command(0xA8 + mip, checked((uint)level.Pitch)));
            commands.Add(Command(0xB8 + mip, checked((uint)(BitOperations.Log2((uint)level.Width)
                                                            | (BitOperations.Log2((uint)level.Height) << 8)))));
        }

        foreach (var extra in beforeDraws)
        {
            commands.AddRange(extra);
            commands.Add(Command(4, 0x30003));
            commands.Add(Command(0xFF, 0));
        }

        commands.Add(Command(0x0B, 0));
        var dl = TextureOffset + pointer;
        var vb = dl + commands.Count * 4;
        var data = new byte[vb + beforeDraws.Length * 36];
        WriteU32(data, 0, PspGeMeshFile.Magic);
        WriteU32(data, 8, 0x60);
        WriteU32(data, 0x14, TextureOffset);
        WriteU32(data, 0x18, checked((uint)pointer));
        WriteU32(data, 0x20, checked((uint)vb));
        WriteU32(data, 0x24, checked((uint)(beforeDraws.Length * 36)));
        WriteU32(data, 0x2C, checked((uint)dl));
        WriteU32(data, 0x30, checked((uint)(commands.Count * 4)));
        palette.CopyTo(data, TextureOffset + checked((int)FirstPalette));
        var alternate = palette.ToArray();
        for (var index = 0; index < alternate.Length; index += 4)
        {
            alternate[index] ^= 0x80;
        }

        alternate.CopyTo(data, TextureOffset + checked((int)SecondPalette));
        foreach (var level in levels)
        {
            level.Bytes.CopyTo(data, TextureOffset + level.Pointer);
        }

        for (var index = 0; index < commands.Count; index++)
        {
            WriteU32(data, dl + index * 4, commands[index]);
        }

        for (var draw = 0; draw < beforeDraws.Length; draw++)
        {
            for (var vertex = 0; vertex < 3; vertex++)
            {
                var offset = vb + draw * 36 + vertex * 12;
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 4), 0xFFFF);
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 6), vertex == 1 ? (short)16 : (short)0);
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 10), vertex == 2 ? (short)16 : (short)0);
            }
        }

        return new Fixture(data, expected, levels.Select(level => level.Pointer).ToArray());
    }

    private static int GeOffset(int byteX, int y, int rowBytes)
    {
        return (y / 8) * (rowBytes / 16) * 128 + (byteX / 16) * 128 + (y % 8) * 16 + byteX % 16;
    }

    private static int Align16(int value)
    {
        return (value + 15) & ~15;
    }

    private static uint Command(int opcode, uint argument)
    {
        return checked((uint)opcode << 24) | argument;
    }

    private static uint ReadU32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static void WriteU32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static void SetCommand(byte[] data, int opcode, uint argument)
    {
        WriteU32(data, CommandOffset(data, opcode), Command(opcode, argument));
    }

    private static void RemoveCommand(byte[] data, int opcode)
    {
        WriteU32(data, CommandOffset(data, opcode), 0);
    }

    private static int CommandOffset(byte[] data, int opcode)
    {
        var dl = checked((int)ReadU32(data, 0x2C));
        var size = checked((int)ReadU32(data, 0x30));
        for (var offset = dl; offset < dl + size; offset += 4)
        {
            if (ReadU32(data, offset) >> 24 == (uint)opcode)
            {
                return offset;
            }
        }

        throw new InvalidDataException($"Synthetic command {opcode:X2} missing");
    }

    private static void AssertInvalid(byte[] data)
    {
        Assert.False(PspGeMeshFile.TryInspect(data, out _, out _));
        Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));
    }

    private sealed record Fixture(byte[] Data, byte[] ExpectedRgba, int[] MipPointers);
}
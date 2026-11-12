using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh;

/// <summary>Checks the migrated texture boundary against authored frames and independent legacy pixel decoding.</summary>
public sealed class MeshTextureTransformTests
{
    private const string Animated = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAABAAAAAQAAAAAAAAAAAAEAZAAAg0U8LgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC";
    private const string Rgba16 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAYAAAAiJtFnAAAABGdBTUEAAYagMeiWXwAAACVJREFUeJwVx0ERADAIwLCiAFA8lFNu+QXAYCbiOfy5imZWde8ewkANVUAgthUAAAAASUVORK5CYII=";

    [Theory]
    [InlineData("luminance", 255, 255, 255, 18)]
    [InlineData("additive", 85, 170, 255, 30)]
    [InlineData("scale", 20, 40, 60, 64)]
    [InlineData("blend", 0, 0, 0, 30)]
    [InlineData("color-key", 20, 40, 60, 128)]
    [InlineData("external-mask", 0, 0, 0, 0)]
    public void RootTransformKeepsLaterAnimatedCanvasAndOriginalInput(string operation, int red, int green, int blue, int alpha)
    {
        var encoded = Convert.FromBase64String(Animated);
        var original = encoded.ToArray();
        using var old = Image.Load<Rgba32>(encoded);
        Assert.Equal(2, old.Frames.Count);
        Assert.Equal(new Rgba32(20, 40, 60, 128), old[0, 0]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), old.Frames[1][0, 0]);

        var result = Transform(operation, encoded);

        using var decoded = Image.Load<Rgba32>(result);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.Equal(new Rgba32((byte)red, (byte)green, (byte)blue, (byte)alpha), decoded[0, 0]);
        Assert.Equal(old.Frames[1][0, 0], decoded.Frames[1][0, 0]);
        Assert.Equal(original, encoded);
        if (operation == "color-key") Assert.Same(encoded, result);
    }

    [Fact]
    public void ColorKeyUsesTheExistingRampAndLeavesLaterCanvasIntact()
    {
        var encoded = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAQAAAAAAAAAAAAEAZAAAu2BQUwAAABFJREFUeJxj+M/w//8vll8NABleBXYwDrjTAAAAGmZjVEwAAAABAAAAAgAAAAEAAAAAAAAAAAABAGQAACATuocAAAASZmRBVAAAAAJ4nGNgYPj/H4QBDfsD/a6UELEAAAAASUVORK5CYII=");
        var original = encoded.ToArray();
        var result = MeshTextureHelper.ApplyColorKey(encoded);
        Assert.True(result.HasAlpha);
        using var image = Image.Load<Rgba32>(result.Bytes);
        Assert.Equal(2, image.Frames.Count);
        Assert.Equal(new Rgba32(0, 0, 0, 0), image[0, 0]);
        Assert.Equal(new Rgba32(250, 4, 250, 56), image[1, 0]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), image.Frames[1][0, 0]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), image.Frames[1][1, 0]);
        Assert.Equal(original, encoded);
    }

    [Fact]
    public void ScaleRetainsLegacyRgba8WorkingSamplesForSixteenBitSource()
    {
        var encoded = Convert.FromBase64String(Rgba16);
        var original = encoded.ToArray();
        using var expected = Image.Load<Rgba32>(encoded);
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
        {
            var pixel = expected[x, y];
            pixel.A = (byte)Math.Clamp((int)MathF.Round(pixel.A * 0.5f), 0, 255);
            expected[x, y] = pixel;
        }
        using var legacyOutput = new MemoryStream();
        expected.SaveAsPng(legacyOutput);
        var actual = MeshTextureHelper.ScaleTextureAlpha(encoded, 0.5f);
        Assert.Equal(legacyOutput.ToArray()[24], actual[24]);
        using var decoded = Image.Load<Rgba64>(actual);
        using var legacy = Image.Load<Rgba64>(legacyOutput.ToArray());
        for (var y = 0; y < legacy.Height; y++)
        for (var x = 0; x < legacy.Width; x++) Assert.Equal(legacy[x, y], decoded[x, y]);
        Assert.Equal(original, encoded);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(32)]
    public void LooseDdsPreservesPackedBgrChannelsAndAuthoredAlpha(int bits)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-packed-dds-");
        try
        {
            var encoded = Dds(bits);
            var path = Path.Combine(directory.FullName, "literal.dds");
            File.WriteAllBytes(path, encoded);
            var result = MeshTextureHelper.LoadTexture([directory.FullName], "literal", ddxTextures: null);
            Assert.NotNull(result);
            Assert.Equal(bits == 32, result.Value.HasAlpha);
            using var pixels = Image.Load<Rgba32>(result.Value.Bytes);
            Assert.Equal(2, pixels.Width);
            Assert.Equal(1, pixels.Height);
            Assert.Equal(new Rgba32(30, 20, 10, bits == 32 ? (byte)128 : (byte)255), pixels[0, 0]);
            Assert.Equal(new Rgba32(60, 50, 40, 255), pixels[1, 0]);
            Assert.Equal(encoded, File.ReadAllBytes(path));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void MalformedLaterFrameStillFailsEvenForAnUnchangedRoot()
    {
        var encoded = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAAAAAAAAQAAAAAAAAAAAAEAZAAAVKe8dgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC");
        var original = encoded.ToArray();
        Assert.Throws<InvalidDataException>(() => MeshTextureHelper.ApplyColorKey(encoded));
        Assert.Equal(original, encoded);
    }

    private static byte[] Transform(string operation, byte[] encoded) => operation switch
    {
        "luminance" => MeshTextureHelper.ConvertLuminanceToAlpha(encoded),
        "additive" => MeshTextureHelper.ConvertAdditiveBlendTexture(encoded),
        "scale" => MeshTextureHelper.ScaleTextureAlpha(encoded, 0.5f),
        "blend" => MeshTextureHelper.ConvertBlendTexture(encoded, 0, 0, 0),
        "color-key" => MeshTextureHelper.ApplyColorKey(encoded).Bytes,
        "external-mask" => MeshTextureHelper.ApplyExternalMagentaMask(encoded, MagentaMask()).Bytes,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static byte[] MagentaMask()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(255, 0, 255, 255));
        using var output = new MemoryStream();
        image.SaveAsBmp(output);
        return output.ToArray();
    }

    private static byte[] Dds(int bits)
    {
        var bytes = new byte[136];
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        U32(0, 0x20534444); U32(4, 124); U32(8, 0x100F); U32(12, 1); U32(16, 2); U32(20, 8);
        U32(76, 32); U32(80, bits == 32 ? 0x41u : 0x40u); U32(88, (uint)bits);
        U32(92, 0x00FF0000); U32(96, 0x0000FF00); U32(100, 0x000000FF);
        U32(104, bits == 32 ? 0xFF000000u : 0u); U32(108, 0x1000);
        byte[] packed = bits == 32 ? [10, 20, 30, 128, 40, 50, 60, 255] : [10, 20, 30, 40, 50, 60, 0, 0];
        packed.CopyTo(bytes, 128);
        return bytes;
    }
}

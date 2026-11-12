using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendPackageTextureDecodeTests
{
    // Independently authored 2x2 PNGs, with linear gAMA, transparent colored samples,
    // different rows, and (for RGBA16) values on both sides of down-quantization boundaries.
    private const string Rgba8 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAABGdBTUEAAYagMeiWXwAAABpJREFUeJxj4BKRYxDRsGlg+M/A8J+RifkfABw3BDcoe7yyAAAAAElFTkSuQmCC";
    private const string Rgba16 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAYAAAAiJtFnAAAABGdBTUEAAYagMeiWXwAAACVJREFUeJwVx0ERADAIwLCiAFA8lFNu+QXAYCbiOfy5imZWde8ewkANVUAgthUAAAAASUVORK5CYII=";
    private const string Indexed = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACAgMAAAAP2OW3AAAABGdBTUEAAYagMeiWXwAAAAxQTFRFChQeFCg8/wAAAQIDAtOOngAAAAR0Uk5TAID//puHX3MAAAAMSURBVHicYxBg2AAAAOQAwSeo6FcAAAAASUVORK5CYII=";

    [Theory]
    [InlineData(Rgba8)]
    [InlineData(Rgba16)]
    [InlineData(Indexed)]
    public void Write_PreservesDecodedTexturePixelsAndSamplerMetadata(string encoded)
    {
        var png = Convert.FromBase64String(encoded);
        var original = png.ToArray();
        using var legacy = Image.Load<Rgba32>(png);
        var expected = new byte[legacy.Width * legacy.Height * 4];
        legacy.CopyPixelDataTo(expected);
        var document = Document(png);
        using var output = new MemoryStream();

        BlendPackageWriter.Write(document, output, "texture.blend");

        Assert.True(output.CanWrite);
        Assert.Equal(original, png);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
        using var manifestInput = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestInput);
        var textures = manifest.RootElement.GetProperty("Textures");
        Assert.Equal(2, textures.GetArrayLength());
        for (var index = 0; index < 2; index++)
        {
            var texture = textures[index];
            Assert.Equal(2, texture.GetProperty("Width").GetInt32());
            Assert.Equal(2, texture.GetProperty("Height").GetInt32());
            Assert.Equal("ClampToEdge", texture.GetProperty("WrapU").GetString());
            Assert.Equal("MirroredRepeat", texture.GetProperty("WrapV").GetString());
            Assert.True(texture.GetProperty("NearestFilter").GetBoolean());
            Assert.Equal(0x12345678u + (uint)index, texture.GetProperty("NativeChecksum").GetUInt32());
            var path = texture.GetProperty("RgbaPath").GetString()!;
            Assert.Equal($"textures/{index:D4}_same_name.rgba", path);
            using var entry = archive.GetEntry(path)!.Open();
            using var pixels = new MemoryStream();
            entry.CopyTo(pixels);
            Assert.Equal(expected, pixels.ToArray());
        }
        Assert.Equal(2, archive.Entries.Count(entry => entry.FullName.StartsWith("textures/", StringComparison.Ordinal)));
    }

    [Fact]
    public void Write_RejectsMalformedLaterApngFrameBeforePublishingTexturePixels()
    {
        // First frame is valid. The second fcTL has zero width and a correct CRC.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAAAAAAAAQAAAAAAAAAAAAEAZAAAVKe8dgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC");
        var original = png.ToArray();
        using var output = new MemoryStream();

        Assert.Throws<InvalidDataException>(() =>
            BlendPackageWriter.Write(Document(png), output, "invalid.blend"));

        Assert.True(output.CanWrite);
        Assert.Equal(original, png);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
        Assert.Empty(archive.Entries);
    }

    private static ModelDocument Document(byte[] png)
    {
        var document = new ModelDocument { Name = "texture" };
        var skeleton = new ModelSkeleton { Name = "root" };
        skeleton.Bones.Add(new ModelBone { Name = "root" });
        document.Skeletons.Add(skeleton);
        for (var index = 0; index < 2; index++)
        {
            document.Textures.Add(new ModelTexture
            {
                Name = "same_name", PngBytes = png,
                WrapU = ModelTextureWrap.ClampToEdge, WrapV = ModelTextureWrap.MirroredRepeat,
                NearestFilter = true, NativeChecksum = 0x12345678u + (uint)index
            });
        }
        return document;
    }
}

using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class InfospaceImageCommandTests
{
    [Fact]
    public void Execute_MalformedStandaloneBankReturnsFailureWithoutOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), "NsMultitool_Infospace_Invalid_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "invalid.bin");
            var output = Path.Combine(root, "output");
            File.WriteAllBytes(source, [0, 12, 0, 1]);
            Assert.Equal(1, InfospaceImageCommand.Execute(source, output, TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            Assert.Equal(new byte[] { 0, 12, 0, 1 }, File.ReadAllBytes(source));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Execute_NestedJarExportsExactPixelsAndPhysicalMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "NsMultitool_Infospace_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bank = InfospaceImageBankTests.Bank(InfospaceImageBankTests.Body(2, 1,
                [255, 0, 255, 0, 255, 0], [0x11]));
            var raw = new byte[15 + bank.Length];
            BinaryPrimitives.WriteInt32BigEndian(raw, raw.Length - 4);
            raw[4] = 1;
            raw[5] = 96;
            BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(11), bank.Length);
            bank.CopyTo(raw, 15);
            var input = Path.Combine(root, "game.jar");
            File.WriteAllBytes(input, JarArchiveTests.Package(("res.raw", raw)));
            var destination = Path.Combine(root, "output");
            Assert.Equal(0, InfospaceImageCommand.Execute(input, destination, TestContext.Current.CancellationToken));
            var output = Path.Combine(destination, "game.jar", "res.raw", "resource_096_type_00.bin_images");
            var png = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "image_000_offset_000000.png")));
            Assert.True(png.Success);
            Assert.Equal(InfospaceImageBank.Read(bank)[0].Pixels, png.Textures[0].Pixels);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "images.json")));
            var image = Assert.Single(manifest.RootElement.GetProperty("images").EnumerateArray());
            Assert.Equal(0, image.GetProperty("offset").GetInt32());
            Assert.True(image.GetProperty("transparentIndexZero").GetBoolean());
            Assert.Equal(bank.Length - 2, image.GetProperty("encodedLength").GetInt32());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
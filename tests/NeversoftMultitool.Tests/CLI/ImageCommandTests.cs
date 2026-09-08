using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ImageCommandTests
{
    [Fact]
    public void Execute_DecodesNestedJarResourcesToPng()
    {
        using var fixture = new Fixture();
        var png = StandardImageFileTests.CreateIndexedPng();
        var raw = new byte[15 + png.Length];
        BinaryPrimitives.WriteInt32BigEndian(raw, raw.Length - 4);
        raw[4] = 1;
        raw[5] = 17;
        BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(11), png.Length);
        png.CopyTo(raw, 15);
        var source = Path.Combine(fixture.Root, "game.jar");
        File.WriteAllBytes(source, JarArchiveTests.Package(("res.raw", raw)));
        var output = Path.Combine(fixture.Root, "output");
        Assert.Equal(0, ImageCommand.Execute(source, output, false, TestContext.Current.CancellationToken));
        var decoded =
            StandardImageFile.Parse(
                File.ReadAllBytes(Path.Combine(output, "game.jar", "res.raw", "resource_017_type_00.png")));
        Assert.True(decoded.Success);
        Assert.Equal(StandardImageFile.Parse(png).Textures[0].Pixels, decoded.Textures[0].Pixels);
    }

    [Fact]
    public void Execute_SourcePngCannotBeOverwritten()
    {
        using var fixture = new Fixture();
        var source = Path.Combine(fixture.Root, "image.png");
        var png = StandardImageFileTests.CreateIndexedPng();
        File.WriteAllBytes(source, png);
        Assert.Equal(1, ImageCommand.Execute(source, fixture.Root, false, TestContext.Current.CancellationToken));
        Assert.Equal(png, File.ReadAllBytes(source));
    }

    [Fact]
    public void Execute_StaticGifExportsAsPngWithSourceSuffix()
    {
        using var fixture = new Fixture();
        var source = Path.Combine(fixture.Root, "splash.gif");
        File.WriteAllBytes(source, StandardImageFileTests.CreateStaticGif());
        Assert.Equal(0, ImageCommand.Execute(source, fixture.Root, false, TestContext.Current.CancellationToken));
        var output = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(fixture.Root, "splash.gif.png")));
        Assert.True(output.Success);
        Assert.Equal(StandardImageFile.Parse(File.ReadAllBytes(source)).Textures[0].Pixels, output.Textures[0].Pixels);
    }

    [Fact]
    public void Execute_FolderPreservesDirectoriesAndConvertsBmp()
    {
        using var fixture = new Fixture();
        var folder = Path.Combine(fixture.Root, "input");
        Directory.CreateDirectory(Path.Combine(folder, "textures"));
        File.WriteAllBytes(Path.Combine(folder, "textures", "sky.bmp"), StandardImageFileTests.CreateIndexedBmp());
        var output = Path.Combine(folder, "export");
        Assert.Equal(0, ImageCommand.Execute(folder, output, false, TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(output, "textures", "sky.bmp.png")));
        Assert.Equal(0, ImageCommand.Execute(folder, output, false, TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(output, "*.png", SearchOption.AllDirectories));
    }

    private sealed class Fixture : IDisposable
    {
        internal Fixture()
        {
            Directory.CreateDirectory(Root);
        }

        internal string Root { get; } =
            Path.Combine(Path.GetTempPath(), "NsMultitool_Images_" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            Directory.Delete(Root, true);
        }
    }
}
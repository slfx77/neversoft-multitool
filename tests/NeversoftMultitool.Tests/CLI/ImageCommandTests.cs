using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ImageCommandTests(TestPaths paths)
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

    [Theory]
    [InlineData(false, ".pimg")]
    [InlineData(true, ".pimg")]
    [InlineData(false, ".pimg.ps2")]
    [InlineData(true, ".pimg.ps2")]
    public void Execute_ParticleImageRequiresRecognizedContent(bool archive, string extension)
    {
        using var fixture = new Fixture();
        var pixels = new byte[] { 0x22, 0x66, 0x33, 0x44 };
        var bytes = new byte[32 + pixels.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), PspImgFile.Project8FinalBuildWord);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 1);
        pixels.CopyTo(bytes, 32);
        var invalid = bytes.ToArray();
        invalid[4] ^= 1;
        var output = Path.Combine(fixture.Root, "output");
        var validName = "spark" + extension;
        var invalidName = "bad" + extension;
        var validOutput = Path.Combine(output, validName + ".png");
        var token = TestContext.Current.CancellationToken;

        if (archive)
        {
            var input = Path.Combine(fixture.Root, "effects.jar");
            File.WriteAllBytes(input, JarArchiveTests.Package((validName, bytes), (invalidName, invalid)));
            Assert.Equal(1, ImageCommand.Execute(input, output, false, token));
            validOutput = Path.Combine(output, "effects.jar", validName + ".png");
        }
        else
        {
            var input = Path.Combine(fixture.Root, validName);
            var bad = Path.Combine(fixture.Root, invalidName);
            File.WriteAllBytes(input, bytes);
            File.WriteAllBytes(bad, invalid);
            Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbeTexture.Probe(input, token).Support);
            Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbeTexture.Probe(bad, token).Support);
            Assert.Equal(0, ImageCommand.Execute(input, output, false, token));
            Assert.Equal(1, ImageCommand.Execute(bad, output, false, token));
        }

        Assert.Equal(validOutput, Assert.Single(Directory.GetFiles(output, "*.png", SearchOption.AllDirectories)));
        var image = Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(validOutput)).Textures);
        Assert.Equal(pixels, image.Pixels);
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-10-29, X360 - Final)",
        "Compressed/Worlds/Global/global.pak/APM_water_splash01.pimg.xen", 32)]
    [InlineData("Tony Hawk's American Wasteland (2005-8-22, GC - Final)",
        "worlds/Global/global.apk/APM_water_splash01.pimg.ngc", 32)]
    [InlineData("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)",
        "DATAP/worlds/global/global.pak/000505B0.pimg", 64)]
    [InlineData("Tony Hawk's American Wasteland (2006-3-1, PC - Final)",
        "Installed/program files/Aspyr Media, Inc/THAW/Game/data/worlds/Global/global.pak/0016A480.pimg", 64)]
    [InlineData("Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
        "PSP_GAME/USRDIR/datap/missions/worldzones/m_dj_classic_tier1/m_dj_classic_tier1.pak/mission_00000510.pimg", 16)]
    [InlineData("Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)",
        "PSP_GAME/USRDIR/datap/missions/worldzones/m_dj_classic_tier1/m_dj_classic_tier1.pak/mission_00000510.pimg", 16)]
    public void Execute_RetailParticleImagesDecodeThroughTheOrdinaryCommand(string build, string member, int side)
    {
        var input = Path.Combine(paths.SampleBuildsDir ?? "", build, member);
        Assert.SkipWhen(paths.SampleBuildsDir is null || !File.Exists(input), $"Retail particle texture unavailable: {member}");
        using var fixture = new Fixture();
        Assert.Equal(0, ImageCommand.Execute(input, fixture.Root, false, TestContext.Current.CancellationToken));
        var output = Path.Combine(fixture.Root, Path.GetFileName(input) + ".png");
        var image = Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(output)).Textures);
        Assert.Equal((side, side), (image.Width, image.Height));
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

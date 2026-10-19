using NeversoftMultitool.Core.Formats.Mesh;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh;

/// <summary>Exercises Shared alpha discovery through the actual loose-texture adapter and its original byte-retention policy.</summary>
public sealed class MeshTextureHelperAlphaTests : IDisposable
{
    private static readonly byte[] TruncatedPng = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nmt-mesh-alpha-");

    /// <summary>Only the last pixel varies, covering opaque, binary and soft alpha without replacing encoded texture bytes.</summary>
    /// <param name="alpha">The last root-frame pixel's original alpha value.</param>
    /// <param name="expectedAlpha">The expected advisory material classification.</param>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(254, true)]
    [InlineData(255, false)]
    public void LoadTexturePreservesPngBytesAndDetectsLastPixelAlpha(int alpha, bool expectedAlpha)
    {
        using var image = new Image<Rgba32>(2, 2, new Rgba32(17, 34, 51, 255));
        image[1, 1] = new Rgba32(68, 85, 102, (byte)alpha);
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        var original = encoded.ToArray();
        var path = Path.Combine(_directory.FullName, "sample.png");
        File.WriteAllBytes(path, original);

        var loaded = MeshTextureHelper.LoadTexture([_directory.FullName], "sample", ddxTextures: null);

        Assert.NotNull(loaded);
        Assert.Equal(expectedAlpha, loaded.Value.HasAlpha);
        Assert.Equal(original, loaded.Value.Bytes);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    /// <summary>Malformed PNG data remains the selected raw texture with unknown alpha rather than becoming missing or trying DDS.</summary>
    [Fact]
    public void MalformedPngRetainsOriginalBytesAndPngPriorityWithFalseAdvisoryAlpha()
    {
        File.WriteAllBytes(Path.Combine(_directory.FullName, "sample.png"), TruncatedPng);
        File.WriteAllText(Path.Combine(_directory.FullName, "sample.dds"), "Not a replacement for the selected PNG.");

        var loaded = MeshTextureHelper.LoadTexture([_directory.FullName], "sample", ddxTextures: null);

        Assert.NotNull(loaded);
        Assert.False(loaded.Value.HasAlpha);
        Assert.Equal(TruncatedPng, loaded.Value.Bytes);
    }

    /// <summary>Removes only this test instance's uniquely created temporary fixture directory.</summary>
    public void Dispose() => _directory.Delete(recursive: true);
}

using NeversoftMultitool.Core.BinaryIO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks PNG file pixels, validation boundaries and staged publication through NMT's public writers.</summary>
public sealed class SharedImageFileWriterTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates one bounded synthetic directory beneath the checkout's ignored TestOutput folder.</summary>
    public SharedImageFileWriterTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "shared-image-file-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>RGBA replacement preserves row order, partial alpha, transparent RGB and unused trailing input.</summary>
    [Fact]
    public void RgbaFilePreservesRowsAndStraightAlphaWithTrailingBytes()
    {
        byte[] pixels =
        [
            11, 22, 33, 0, 44, 55, 66, 127,
            77, 88, 99, 255, 101, 102, 103, 1,
            201, 202, 203
        ];
        var original = pixels.ToArray();
        var path = Path.Combine(_directory, "rgba.png");
        File.WriteAllBytes(path, [91, 92, 93]);

        ImageWriter.WritePng(path, 2, 2, pixels);

        Assert.Equal(original, pixels);
        AssertPixels(path, 2, 2,
            new Rgba32(11, 22, 33, 0), new Rgba32(44, 55, 66, 127),
            new Rgba32(77, 88, 99, 255), new Rgba32(101, 102, 103, 1));
        AssertOnlyFiles(path);
    }

    /// <summary>RGB input retains distinct rows, opaque colors and an eight-bit RGB PNG declaration without alpha.</summary>
    [Fact]
    public void RgbFileRetainsRgb24DeclarationAndIgnoresTrailingBytes()
    {
        byte[] pixels = [1, 2, 3, 4, 5, 6, 21, 22, 23, 31, 32, 33, 201, 202];
        var original = pixels.ToArray();
        var path = Path.Combine(_directory, "new-parent", "rgb.png");

        ImageWriter.WritePngRgb(path, 2, 2, pixels);

        Assert.Equal(original, pixels);
        var png = File.ReadAllBytes(path);
        Assert.True(png.AsSpan(12, 4).SequenceEqual("IHDR"u8));
        Assert.Equal((byte)8, png[24]); // Eight bits per channel.
        Assert.Equal((byte)2, png[25]); // PNG truecolor RGB, with no alpha channel.
        AssertPixels(path, 2, 2,
            new Rgba32(1, 2, 3, 255), new Rgba32(4, 5, 6, 255),
            new Rgba32(21, 22, 23, 255), new Rgba32(31, 32, 33, 255));
        AssertOnlyFiles(path);
    }

    /// <summary>Invalid pixel input neither creates a new parent nor changes an existing destination.</summary>
    /// <param name="rgb">Whether the public RGB24 writer is being exercised instead of RGBA8.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidInputFailsBeforeDirectoryCreationOrDestinationReplacement(bool rgb)
    {
        byte[] pixels = rgb ? [1, 2] : [1, 2, 3];
        var original = pixels.ToArray();
        var absentParent = Path.Combine(_directory, "not-created");
        var absentPath = Path.Combine(absentParent, "invalid.png");
        var existingPath = Path.Combine(_directory, "existing.png");
        byte[] sentinel = [81, 82, 83, 84];
        File.WriteAllBytes(existingPath, sentinel);

        Assert.ThrowsAny<ArgumentException>(() => Write(rgb, absentPath, 1, 1, pixels));
        Assert.ThrowsAny<ArgumentException>(() => Write(rgb, existingPath, 1, 1, pixels));
        byte[] completePixel = rgb ? [1, 2, 3] : [1, 2, 3, 4];
        Assert.ThrowsAny<ArgumentException>(() => Write(rgb, existingPath, 0, 1, completePixel));

        Assert.Equal(original, pixels);
        Assert.False(Directory.Exists(absentParent));
        Assert.Equal(sentinel, File.ReadAllBytes(existingPath));
        AssertOnlyFiles(existingPath);
    }

    /// <summary>A conflicting destination directory survives failed publication alongside the earlier completed PNG.</summary>
    /// <param name="rgb">Whether the public RGB24 writer is being exercised instead of RGBA8.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedPublicationPreservesEarlierOutputAndDestinationWithoutTemporaryFiles(bool rgb)
    {
        byte[] pixels = rgb ? [11, 22, 33] : [11, 22, 33, 127];
        var original = pixels.ToArray();
        var earlierPath = Path.Combine(_directory, "earlier.png");
        Write(rgb, earlierPath, 1, 1, pixels);
        var earlierBytes = File.ReadAllBytes(earlierPath);
        var blockedPath = Path.Combine(_directory, "blocked.png");
        Directory.CreateDirectory(blockedPath);
        var sentinelPath = Path.Combine(blockedPath, "sentinel.bin");
        byte[] sentinel = [71, 72, 73, 74];
        File.WriteAllBytes(sentinelPath, sentinel);

        var failure = Record.Exception(() => Write(rgb, blockedPath, 1, 1, pixels));

        Assert.NotNull(failure);
        Assert.True(failure is IOException or UnauthorizedAccessException,
            "The existing destination directory must reject file publication.");
        Assert.Equal(original, pixels);
        Assert.True(Directory.Exists(blockedPath));
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        Assert.Equal(earlierBytes, File.ReadAllBytes(earlierPath));
        AssertPixels(earlierPath, 1, 1, new Rgba32(11, 22, 33, rgb ? (byte)255 : (byte)127));
        AssertOnlyFiles(earlierPath, sentinelPath);
    }

    /// <summary>Invokes the selected public file API without constructing an independent encoder.</summary>
    /// <param name="rgb">Whether to use RGB24 rather than RGBA8.</param>
    /// <param name="path">The caller-selected destination.</param>
    /// <param name="width">The requested width.</param>
    /// <param name="height">The requested height.</param>
    /// <param name="pixels">The borrowed test pixels.</param>
    private static void Write(bool rgb, string path, int width, int height, byte[] pixels)
    {
        if (rgb)
        {
            ImageWriter.WritePngRgb(path, width, height, pixels);
        }
        else
        {
            ImageWriter.WritePng(path, width, height, pixels);
        }
    }

    /// <summary>Compares decoded pixels with literal row-major colors, independently of PNG compressed bytes.</summary>
    /// <param name="path">The completed output file.</param>
    /// <param name="width">The expected width.</param>
    /// <param name="height">The expected height.</param>
    /// <param name="expected">Exactly one independent expected color for each pixel.</param>
    private static void AssertPixels(string path, int width, int height, params Rgba32[] expected)
    {
        Assert.Equal(width * height, expected.Length);
        using var image = Image.Load<Rgba32>(path);
        Assert.Equal((width, height), (image.Width, image.Height));
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index], image[index % width, index / width]);
        }
    }

    /// <summary>Requires the bounded destination to contain only the case's completed outputs and sentinels.</summary>
    /// <param name="expected">Every allowed file, excluding any incomplete temporary file.</param>
    private void AssertOnlyFiles(params string[] expected) => Assert.Equal(
        expected.Order(StringComparer.Ordinal),
        Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    /// <summary>Removes only this test's contained synthetic directory after all image and file handles close.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "shared-image-file-");
}

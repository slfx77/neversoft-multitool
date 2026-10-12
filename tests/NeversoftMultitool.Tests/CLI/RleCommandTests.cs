using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Tests.Core.Formats;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class RleCommandTests(TestPaths paths)
{
    private const string PgWiiBuild = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";

    private static readonly byte[] PngSignature =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The real CLI retains its verbose decoded dimensions after switching to compact registered results.</summary>
    [Fact]
    public void Execute_RegisteredBitmapKeepsVerboseDimensionsAndOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "original.tga"), BuildOnePixelTga());
        var exitCode = -1;

        var text = CliConsoleCapture.Run(() => exitCode = RleCommand.Execute(input, output, 0, true,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, exitCode);
        Assert.Contains("original.tga: 1x1", text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/1 files", text, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(output, "original.png"), Assert.Single(Directory.EnumerateFiles(output, "*.png")));
    }

    /// <summary>A strict registered input failure stops the CLI and keeps failed retirement reachable on the primary exception.</summary>
    /// <param name="cleanupFailures">Whether the first explicit cleanup attempt succeeds or requires a later retry.</param>
    /// <returns>Completion after any retained cleanup has been retried, with the destination untouched.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ExecuteWithInputRetirement_PreservesPrimaryFailureAndRetryableOwner(int cleanupFailures)
    {
        using var temp = new TempDirectory();
        List<string> order = [];
        var pending = new AssetInputRetirementFixture("snapshot", order, cleanupFailures);
        var expected = new IOException("Original strict bitmap input failure.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pending;
        using var source = new WavePassThroughTestSource("broken.png", () => throw expected);
        var output = Path.Combine(temp.Path, "not-created", "broken.png");
        var request = new BitmapConversionRequest(source, null, output, BitmapConversionFailurePolicy.Propagate);

        var actual = Assert.Throws<IOException>(() => RleCommand.ExecuteWithInputRetirement(request,
            TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, pending.Attempts);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        if (cleanupFailures == 0)
        {
            Assert.Null(actual.Data["RleCommand.PendingRetirement"]);
            Assert.Equal(1, pending.SuccessfulDisposals);
        }
        else
        {
            Assert.Same(pending.Failure, actual.Data["RleCommand.InputCleanupFailure"]);
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data["RleCommand.PendingRetirement"]);
            Assert.Same(owner, BitmapConversion.GetRetirement(actual));
            Assert.Equal(0, pending.SuccessfulDisposals);
            await owner.DisposeAsync();
            await owner.DisposeAsync();
            Assert.Equal(2, pending.Attempts);
            Assert.Equal(1, pending.SuccessfulDisposals);
        }
    }

    [Fact]
    public void Execute_MixedBracketedBatch_PreservesSuccessAndReturnsFailure()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[good].tga"), BuildOnePixelTga());
        File.WriteAllBytes(Path.Combine(input, "[bad].rle"), "NOPE"u8.ToArray());

        var result = RleCommand.Execute(
            input,
            output,
            0,
            true,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result);
        var pngPath = Path.Combine(output, "[good].png");
        Assert.Equal(pngPath, Assert.Single(Directory.EnumerateFiles(output, "*.png")));
        Assert.Equal(PngSignature, File.ReadAllBytes(pngPath)[..PngSignature.Length]);
        Assert.False(File.Exists(Path.Combine(output, "[bad].png")));
    }

    [Fact]
    public void Execute_MissingDirectoryFailsAndEmptyDirectorySucceeds()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]");
        var empty = Path.Combine(temp.Path, "empty");
        var missingOutput = Path.Combine(temp.Path, "missing-output");
        var emptyOutput = Path.Combine(temp.Path, "empty-output");
        Directory.CreateDirectory(empty);

        Assert.Equal(1, RleCommand.Execute(
            missing,
            missingOutput,
            0,
            true,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, RleCommand.Execute(
            empty,
            emptyOutput,
            0,
            true,
            TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
    }

    [Fact]
    public void Execute_EmptyDirectoryPreCancelled_PropagatesWithoutOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);

        Assert.Throws<OperationCanceledException>(() => RleCommand.Execute(
            input,
            output,
            0,
            true,
            new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_DifferentFormatsWithSameStem_WriteDistinctOutputs()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "same.bmp"), BuildOnePixelBmp());
        File.WriteAllBytes(Path.Combine(input, "same.tga"), BuildOnePixelTga());

        var result = RleCommand.Execute(
            input,
            output,
            0,
            true,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        var expected = new[]
        {
            Path.Combine(output, "same.png"),
            Path.Combine(output, "same_2.png")
        };
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(output, "*.png").Order(StringComparer.Ordinal));
        Assert.All(expected, path =>
            Assert.Equal(PngSignature, File.ReadAllBytes(path)[..PngSignature.Length]));
    }

    [Fact]
    public void Execute_PngInput_UsesNonDestructiveOutputName()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var sourcePath = Path.Combine(input, "source.png");
        using (var image = new Image<Rgba32>(1, 1, new Rgba32(1, 2, 3, 4)))
        {
            image.SaveAsPng(sourcePath);
        }

        var original = File.ReadAllBytes(sourcePath);

        Assert.Equal(0, RleCommand.Execute(
            input,
            input,
            0,
            true,
            TestContext.Current.CancellationToken));

        Assert.Equal(original, File.ReadAllBytes(sourcePath));
        Assert.Equal(sourcePath, Assert.Single(Directory.EnumerateFiles(input, "*.png")));
    }

    [CorpusFact]
    public void Execute_InPlaceMipTiff_DoesNotOverwriteAuthoredMipNamedPng()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var sourceTiff = paths.FindSampleFile(PgWiiBuild, "Houses_Nixon.tif");
        Assert.SkipWhen(sourceTiff == null, "Five-level TIFF fixture not found");

        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        File.Copy(sourceTiff, Path.Combine(input, "foo.tif"));
        var authoredPng = Path.Combine(input, "foo_mip1.png");
        using (var image = new Image<Rgba32>(1, 1, new Rgba32(1, 2, 3, 4)))
        {
            image.SaveAsPng(authoredPng);
        }

        var originalPng = File.ReadAllBytes(authoredPng);

        Assert.Equal(0, RleCommand.Execute(
            input,
            input,
            0,
            true,
            TestContext.Current.CancellationToken));

        Assert.Equal(originalPng, File.ReadAllBytes(authoredPng));
        Assert.True(File.Exists(Path.Combine(input, "foo_converted.png")));
        Assert.True(File.Exists(Path.Combine(input, "foo_converted_mip1.png")));
    }

    [Fact]
    public void Execute_PreCancelled_DoesNotCreateOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[cancelled].tga"), BuildOnePixelTga());

        Assert.Throws<OperationCanceledException>(() => RleCommand.Execute(
            input,
            output,
            0,
            true,
            new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
    }

    private static byte[] BuildOnePixelTga()
    {
        var data = new byte[21];
        data[2] = 2; // uncompressed true-color image
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 1);
        data[16] = 24;
        data[17] = 0x20; // top-left origin
        data[18] = 0x33; // blue
        data[19] = 0x22; // green
        data[20] = 0x11; // red
        return data;
    }

    private static byte[] BuildOnePixelBmp()
    {
        var data = new byte[58];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 24);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(34), 4);
        data[54] = 0x66; // blue
        data[55] = 0x55; // green
        data[56] = 0x44; // red
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-rle-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}

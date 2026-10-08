using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Tests.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Tests.Core.Formats.Texture.Psx;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Checks texture extraction against real image bytes, archive occurrences and existing PSX read policies.</summary>
public sealed class TextureExtractionOperationTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded synthetic fixture directory under the current checkout's TestOutput folder.</summary>
    public TextureExtractionOperationTests()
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
        _directory = Path.Combine(_outputRoot, "texture-operation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Standard images preserve the requested folder policy and skip prior output without changing either file.</summary>
    /// <param name="createSubdirectories">Whether the relative source directories belong in the output path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StandardPngPreservesRelativePathPixelsAndExistingOutput(bool createSubdirectories)
    {
        var color = new Rgba32(17, 61, 123, 128);
        var original = CreatePng(color);
        var input = Path.Combine(_directory, "physical.png");
        var output = Path.Combine(_directory, "output");
        File.WriteAllBytes(input, original);
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "selected.png",
            "textures/selected.png", TextureFileFormat.StandardImage, output, createSubdirectories, false, false);

        var result = TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = createSubdirectories
            ? Path.Combine(output, "textures", "selected.png")
            : Path.Combine(output, "selected.png");
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        using (var image = Image.Load<Rgba32>(destination))
        {
            Assert.Equal((1, 1), (image.Width, image.Height));
            Assert.Equal(color, image[0, 0]);
        }

        byte[] previousOutput = [0x10, 0x20, 0x30];
        File.WriteAllBytes(destination, previousOutput);
        var repeated = TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(repeated.Success, repeated.ErrorMessage);
        Assert.True(repeated.Skipped);
        Assert.Equal(1, repeated.TotalTextures);
        Assert.Equal(0, repeated.TexturesWritten);
        Assert.Equal(previousOutput, File.ReadAllBytes(destination));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>A malformed standard image reports failure without inventing textures, skips or output files.</summary>
    [Fact]
    public void MalformedPngPreservesFailureCountsAndSource()
    {
        var input = Path.Combine(_directory, "broken.png");
        var output = Path.Combine(_directory, "output");
        byte[] original = [0x89, 0x50, 0x4e, 0x47];
        File.WriteAllBytes(input, original);

        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(
            new FileSystemAssetSource(input), "broken.png", "broken.png", TextureFileFormat.StandardImage,
            output, true, false, false), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>Duplicate archive names retain the selected occurrence and extraction leaves the borrowed owner usable.</summary>
    [Fact]
    public void ArchivePngUsesSelectedOccurrenceAndRetainsOwner()
    {
        var archivePath = Path.Combine(_directory, "bundle.zip");
        var output = Path.Combine(_directory, "output");
        var first = CreatePng(new Rgba32(255, 0, 0, 255));
        var color = new Rgba32(0, 255, 0, 128);
        var second = CreatePng(color);
        using (var stream = File.Create(archivePath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var bytes in new[] { first, second })
            {
                using var payload = archive.CreateEntry("textures/same.png", CompressionLevel.NoCompression).Open();
                payload.Write(bytes);
            }
        }

        var originalArchive = File.ReadAllBytes(archivePath);
        var backend = ArchiveAssetBackend.TryOpenIncludingZip(archivePath);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        Assert.Equal(2, backend.Entries.Count);
        var source = new ArchiveAssetSource(backend, backend.Entries[1]);
        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(source, "same.png",
            "bundle.zip::textures/same.png", TextureFileFormat.StandardImage, output, true, false, false),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Path.Combine(output, "bundle.zip", "textures", "same.png");
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal(color, image[0, 0]);
        Assert.Equal(second, source.ReadBytes());
        Assert.Equal(first, backend.ReadEntryBytes(backend.Entries[0]));
        Assert.Equal(originalArchive, File.ReadAllBytes(archivePath));
    }

    /// <summary>Both PSX read policies retain output options, native names, decoded pixels and logical texture counts.</summary>
    /// <param name="useFileStream">Selects the CLI's physical-stream policy instead of the GUI's byte read.</param>
    /// <param name="writeDds">Whether the single-surface DDS companion is requested alongside the PNG.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PsxByteAndFilePoliciesRetainDecodedOutput(bool useFileStream, bool writeDds)
    {
        var original = CreateRectanglePsx();
        var input = Path.Combine(_directory, "model.psx");
        var output = Path.Combine(_directory, "output");
        File.WriteAllBytes(input, original);

        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(
            new FileSystemAssetSource(input), "model.psx", "model.psx", TextureFileFormat.Psx,
            output, true, writeDds, true, useFileStream), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Path.Combine(output, "model", "model_0000002C.png");
        var ddsPath = Path.ChangeExtension(destination, ".dds");
        string[] expectedOutputs = writeDds ? [destination, ddsPath] : [destination];
        Assert.Equal(expectedOutputs.Order(StringComparer.Ordinal),
            Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        // The source has no stored mip chain, so requesting an atlas must not invent one.
        Assert.False(File.Exists(Path.Combine(output, "model", "model_0000002C_mips.png")));
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal((1, 2), (image.Width, image.Height));
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), image[0, 1]);
        if (writeDds)
        {
            var header = DdsTestReader.ReadHeader(ddsPath);
            Assert.Equal((1, 2), (header.Width, header.Height));
            Assert.Equal(ColorFormat.Rgb565, header.Format);
            Assert.Equal(0x100Fu, header.Flags);
            Assert.Equal(0u, header.MipMapCount);
            Assert.Equal(0x1000u, header.Caps);
            Assert.Equal(132L, new FileInfo(ddsPath).Length);
            var surface = DdsTestReader.ReadMainSurface(ddsPath);
            Assert.Equal(new ushort[] { 0xF800, 0x07E0 }, surface.Pixels);
        }
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>The CLI stream route retains returned file errors while GUI byte reads throw; pre-cancellation wins first.</summary>
    [Fact]
    public void MissingPsxPreservesReadPolicyAndPreCancellation()
    {
        var input = Path.Combine(_directory, "missing.psx");
        var output = Path.Combine(_directory, "output");
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "missing.psx", "missing.psx",
            TextureFileFormat.Psx, output, true, true, true);

        Assert.Throws<FileNotFoundException>(() =>
            TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken));
        var result = TextureExtractionOperation.Execute(request with { UseFileStream = true },
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Equal(0, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        var canceled = new CancellationToken(true);
        var error = Assert.ThrowsAny<OperationCanceledException>(() => TextureExtractionOperation.Execute(request, canceled));
        Assert.Equal(canceled, error.CancellationToken);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>A planned NGC collision stem controls the output folder while preserving decoded pixels and input bytes.</summary>
    [Fact]
    public void NgcExplicitStemPreservesPixelsAndOverridesOriginalName()
    {
        var original = NgcTexTestBuilder.CreateDictionary();
        var input = Path.Combine(_directory, "original.tex.ngc");
        var output = Path.Combine(_directory, "output");
        const string plannedStem = "original_17a26b30";
        File.WriteAllBytes(input, original);

        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(
            new FileSystemAssetSource(input), "original.tex.ngc", "models/original.tex.ngc", TextureFileFormat.NgcTex,
            output, true, false, false, OutputStem: plannedStem), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(output, plannedStem), Path.GetDirectoryName(destination));
        Assert.False(Directory.Exists(Path.Combine(output, "original")));
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal((4, 4), (image.Width, image.Height));
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                Assert.Equal(new Rgba32(255, 0, 0, 255), image[x, y]);
            }
        }

        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>Unsupported NGC dictionaries retain the parser's exact diagnostic without creating output.</summary>
    [Fact]
    public void NgcMalformedDictionaryPreservesParserErrorAndSource()
    {
        var original = NgcTexTestBuilder.CreateDictionary(0, 0);
        var input = Path.Combine(_directory, "broken.tex.ngc");
        var output = Path.Combine(_directory, "output");
        File.WriteAllBytes(input, original);
        var parsed = NgcTexFile.Parse(original);
        Assert.False(parsed.Success);
        Assert.False(string.IsNullOrWhiteSpace(parsed.ErrorMessage));

        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(
            new FileSystemAssetSource(input), "broken.tex.ngc", "broken.tex.ngc", TextureFileFormat.NgcTex,
            output, true, false, false, OutputStem: "planned"), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.Equal(parsed.ErrorMessage, result.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>Invalid explicit stems are rejected before reading a missing input or creating an output directory.</summary>
    /// <param name="stem">A stem that is empty or does not name one safe relative path component.</param>
    [Theory]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("/escape")]
    public void NgcInvalidStemFailsBeforeReadingOrWriting(string stem)
    {
        var input = Path.Combine(_directory, "missing.tex.ngc");
        var output = Path.Combine(_directory, "output");
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "missing.tex.ngc",
            "missing.tex.ngc", TextureFileFormat.NgcTex, output, true, false, false, OutputStem: stem);

        Assert.ThrowsAny<ArgumentException>(() =>
            TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(input));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
    }

    /// <summary>Encodes one known RGBA pixel as a complete PNG with valid checksums.</summary>
    /// <param name="color">The exact decoded pixel expected after extraction.</param>
    /// <returns>The encoded synthetic image.</returns>
    private static byte[] CreatePng(Rgba32 color)
    {
        using var image = new Image<Rgba32>(1, 1, color);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    /// <summary>Builds a one-texture PSX library containing a one-by-two RGB565 rectangle with red and green pixels.</summary>
    /// <returns>The complete 76-byte library with no model records or palettes.</returns>
    private static byte[] CreateRectanglePsx()
    {
        var data = new byte[76];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x00020004);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x10);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 0xdeadc0de);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 0x48);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), 65536);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(60), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(62), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(64), 0x0901);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(68), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(72), 0xf800);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(74), 0x07e0);
        return data;
    }

    /// <summary>Removes only this test's verified synthetic fixture directory, rejecting unexpected paths or links.</summary>
    public void Dispose()
    {
        TestDirectoryCleanup.Delete(_directory, _outputRoot, "texture-operation-");
    }
}

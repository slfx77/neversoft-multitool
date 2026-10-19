using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Tests.Core.Formats.Texture.Psx;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Checks texture extraction against real image bytes, archive occurrences and existing PSX read policies.</summary>
public sealed class TextureExtractionOperationTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>The exact RGB565 samples emitted by the registered synthetic PSX rectangle.</summary>
    private static readonly ushort[] _registeredPsxPixels = [0xF800, 0x07E0];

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

    /// <summary>The registered image executable preserves the selected archive occurrence, folder options, pixels and borrowed owner.</summary>
    /// <param name="createSubdirectories">Whether the original nested relative path belongs in the output.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredImagePreservesOccurrencePixelsAndBorrowedOwner(bool createSubdirectories)
    {
        var archivePath = Path.Combine(_directory, "bundle.zip");
        var output = Path.Combine(_directory, "registered");
        var first = CreatePng(new Rgba32(255, 0, 0, 255));
        var color = new Rgba32(0, 255, 0, 128);
        var selected = CreatePng(color);
        using (var stream = File.Create(archivePath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var bytes in new[] { first, selected })
            {
                await using var payload = await archive.CreateEntry("textures/same.png", CompressionLevel.NoCompression)
                    .OpenAsync(TestContext.Current.CancellationToken);
                await payload.WriteAsync(bytes.AsMemory(), TestContext.Current.CancellationToken);
            }
        }
        var original = await File.ReadAllBytesAsync(archivePath, TestContext.Current.CancellationToken);
        var backend = ArchiveAssetBackend.TryOpenIncludingZip(archivePath);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var source = new ArchiveAssetSource(backend, backend.Entries[1]);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var descriptor = registry.Find("texture.extract.standard-image");
        Assert.NotNull(descriptor);
        Assert.Empty(descriptor.RequiredDependencies);
        var request = new TextureExtractionRequest(source, "same.png", "bundle.zip::textures/same.png",
            TextureFileFormat.StandardImage, output, createSubdirectories, false, false);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            descriptor.Id, request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.TexturesWritten);
        var destination = createSubdirectories
            ? Path.Combine(output, "bundle.zip", "textures", "same.png")
            : Path.Combine(output, "same.png");
        using var image = await Image.LoadAsync<Rgba32>(destination, TestContext.Current.CancellationToken);
        Assert.Equal(color, image[0, 0]);
        Assert.Equal(selected, source.ReadBytes());
        Assert.Equal(first, backend.ReadEntryBytes(backend.Entries[0]));
        Assert.Equal(original, await File.ReadAllBytesAsync(archivePath, TestContext.Current.CancellationToken));

        var repeated = TextureExtractionOperations.Execute(request, TestContext.Current.CancellationToken);
        Assert.True(repeated.Success, repeated.ErrorMessage);
        Assert.True(repeated.Skipped);
        Assert.Equal(0, repeated.TexturesWritten);
        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
    }

    /// <summary>The registered standard-image exporter uses the original seekable or forward cursor and writes literal RGBA pixels.</summary>
    /// <param name="seekable">Whether the original source permits direct decoding or needs bounded capture.</param>
    /// <returns>Completion after registered output pixels and the retained source are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredStandardImageStreamsPixelsAndRetainsSource(bool seekable)
    {
        var color = new Rgba32(17, 61, 123, 128);
        var bytes = CreatePng(color);
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("selected.png", () => cursor);
        var output = Path.Combine(_directory, "streamed");
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(source, "selected.png", "textures/selected.png",
            TextureFileFormat.StandardImage, output, true, false, false);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.standard-image", request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Path.Combine(output, "textures", "selected.png");
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        using var image = await Image.LoadAsync<Rgba32>(destination, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (image.Width, image.Height));
        Assert.Equal(color, image[0, 0]);
        Assert.Equal(original, bytes);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Read-time cancellation keeps its original token and retires the input before any registered output is published.</summary>
    /// <param name="seekable">Whether cancellation happens during direct reading or forward capture.</param>
    /// <returns>Completion after cancellation, cursor retirement and absence of published files are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredStandardImageCancellationPreventsPublication(bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = CreatePng(new Rgba32(17, 61, 123, 128));
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 12)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("selected.png", () => cursor);
        var output = Path.Combine(_directory, "canceled");
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(source, "selected.png", "textures/selected.png",
            TextureFileFormat.StandardImage, output, true, false, false);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
                "texture.extract.standard-image", request, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Cancellation after successful decode and cursor closure still prevents the registered writer from publishing.</summary>
    /// <returns>Completion after the original token, closed cursor, metadata boundary and empty output tree are checked.</returns>
    [Fact]
    public async Task RegisteredStandardImageLateCancellationPreventsPublication()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new AudioRetirementTestStream(CreatePng(new Rgba32(17, 61, 123, 128)));
        using var original = new WavePassThroughTestSource("selected.png", () => cursor);
        Task? cancellationCompletion = null;
        using var source = new LateCancellationImageSource(original, () =>
        {
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.False(cancellation.IsCancellationRequested);
            cancellationCompletion = cancellation.CancelAsync();
        });
        var output = Path.Combine(_directory, "late-canceled");
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(source, "selected.png", "textures/selected.png",
            TextureFileFormat.StandardImage, output, true, false, false);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
                "texture.extract.standard-image", request, cancellation.Token));

        Assert.NotNull(cancellationCompletion);
        await cancellationCompletion;
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(1, source.PathReads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, original.Opens);
        Assert.Equal(0, original.Reads);
        Assert.False(original.Disposed);
        Assert.False(Directory.Exists(output));
        // No output directory, completed PNG or sibling temporary stage was left behind.
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
    }

    /// <summary>A failed original cursor close prevents publication and remains explicitly retryable without replacing a read failure.</summary>
    /// <param name="readFails">Whether an original read error precedes the independent close failure.</param>
    /// <returns>Completion after the exact cursor retires through its retained owner, without resuming publication.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredStandardImageCleanupFailurePreventsPublication(bool readFails)
    {
        var failure = new IOException("Original registered PNG read failed.");
        var cleanup = new IOException("Original registered PNG close failed.");
        var output = Path.Combine(_directory, "failed-cleanup");
        using var cursor = new AudioRetirementTestStream(CreatePng(new Rgba32(17, 61, 123, 128)))
        {
            ReadFailure = readFails ? failure : null,
            CloseFailure = cleanup,
            CloseFailuresRemaining = 1,
            BeforeClose = () => Assert.False(Directory.Exists(output))
        };
        using var source = new WavePassThroughTestSource("selected.png", () => cursor);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(source, "selected.png", "textures/selected.png",
            TextureFileFormat.StandardImage, output, true, false, false);

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
                "texture.extract.standard-image", request, TestContext.Current.CancellationToken));

        Assert.Same(readFails ? failure : cleanup, actual);
        if (readFails)
        {
            Assert.Same(cleanup, actual.Data["StandardImageFile.InputCleanupFailure"]);
        }
        Assert.False(Directory.Exists(output));
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(TextureSourceDecoding.GetInputRetirement(actual));
        await retirement.DisposeAsync();

        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Image registrations reject another interpretation before reading or disposing the borrowed source.</summary>
    /// <param name="operationId">The ordinary image, next-generation or Xbox family registration to execute.</param>
    /// <param name="canceled">Whether caller cancellation must precede the foreign-format rejection.</param>
    [Theory]
    [InlineData("texture.extract.standard-image", false)]
    [InlineData("texture.extract.standard-image", true)]
    [InlineData("texture.extract.next-gen-tex", false)]
    [InlineData("texture.extract.next-gen-tex", true)]
    [InlineData("texture.extract.xbx-family", false)]
    [InlineData("texture.extract.xbx-family", true)]
    public async Task RegisteredImageRejectsForeignFormatBeforeSourceAccess(string operationId, bool canceled)
    {
        var output = Path.Combine(_directory, "registered");
        using var source = new VideoConversionTestSource(null);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(source, "missing.psx", "missing.psx", TextureFileFormat.Psx,
            output, true, true, true);
        var token = canceled ? new CancellationToken(true) : TestContext.Current.CancellationToken;

        if (canceled)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(operationId, request, token));
            Assert.Equal(token, error.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(() =>
                registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(operationId, request, token));
            Assert.Equal("request", error.ParamName);
        }

        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The Xbox family registration preserves planned names, literal pixels and legacy NGC fallback for ambiguous suffixes.</summary>
    /// <param name="ngcFallback">Whether a GameCube dictionary must pass through the original fallback sequence.</param>
    /// <param name="imageSuffix">Whether output follows the single-image rather than dictionary naming policy.</param>
    /// <returns>Completion after actual PNG pixels, exact planned paths and unchanged original input are checked.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RegisteredXbxFamilyPreservesPlannedOutputPixelsAndFallback(bool ngcFallback, bool imageSuffix)
    {
        var token = TestContext.Current.CancellationToken;
        var fileName = imageSuffix ? "original.img" : "original.tex";
        var input = Path.Combine(_directory, fileName);
        var output = Path.Combine(_directory, "registered");
        byte[] original;
        if (ngcFallback) { original = NgcTexTestBuilder.CreateDictionary(); }
        else { original = imageSuffix ? CreateXboxArgbImage() : CreateXboxArgbDictionary(); }
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        const string planned = "planned_17a26b30";

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.xbx-family", new TextureExtractionRequest(new FileSystemAssetSource(input),
                fileName, fileName, TextureFileFormat.XbxTextureFamily, output, false, false, false,
                OutputStem: planned), token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(imageSuffix ? Path.Combine(output, planned + ".png")
            : Path.Combine(output, planned, "12345678.png"), destination);
        using var image = await Image.LoadAsync<Rgba32>(destination, token);
        Assert.Equal(ngcFallback ? (4, 4) : (1, 1), (image.Width, image.Height));
        Assert.Equal(ngcFallback ? new Rgba32(255, 0, 0, 255) : new Rgba32(17, 34, 51, 255), image[0, 0]);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>A family PNG publication failure propagates its original filesystem error and preserves an earlier completed output.</summary>
    /// <returns>Completion after a blocked destination retains its directory contents, successful PNG and original input.</returns>
    [Fact]
    public async Task RegisteredXbxFamilyPreservesEarlierOutputWhenWriterFails()
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateXboxArgbImage();
        var input = Path.Combine(_directory, "original.img.xbx");
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "original.img.xbx",
            "original.img.xbx", TextureFileFormat.XbxTextureFamily, output, false, false, false,
            OutputStem: "successful");
        var completed = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.xbx-family", request, token);
        Assert.True(completed.Success, completed.ErrorMessage);
        Assert.Equal(1, completed.TexturesWritten);
        var successfulPath = Path.Combine(output, "successful.png");
        var successfulBytes = await File.ReadAllBytesAsync(successfulPath, token);
        var blocked = Directory.CreateDirectory(Path.Combine(output, "planned.png")).FullName;
        var retained = Path.Combine(blocked, "keep.bin");
        await File.WriteAllBytesAsync(retained, new byte[] { 0xA5 }, token);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>("texture.extract.xbx-family",
                request with { OutputStem = "planned" }, token));

        Assert.True(failure is IOException or UnauthorizedAccessException,
            $"Expected an original filesystem publication failure, got {failure.GetType().FullName}.");
        Assert.Equal(successfulBytes, await File.ReadAllBytesAsync(successfulPath, token));
        Assert.Equal(new byte[] { 0xA5 }, await File.ReadAllBytesAsync(retained, token));
        Assert.True(Directory.Exists(blocked));
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>Explicit next-generation and Aspyr names retain their strict parser's diagnostic instead of permissive legacy fallback.</summary>
    /// <param name="fileName">The suffix or delimiter-free filename selecting a strict reader.</param>
    /// <returns>Completion after the original diagnostic and absence of accidental PNG output are checked.</returns>
    [Theory]
    [InlineData("strict.img.xen")]
    [InlineData("strict.img.ps3")]
    [InlineData("strict.tex.dat")]
    [InlineData("alctex.dat")]
    public async Task RegisteredXbxFamilyPreservesStrictParserDiagnostics(string fileName)
    {
        var token = TestContext.Current.CancellationToken;
        var imageSuffix = fileName.Contains(".img.", StringComparison.Ordinal);
        var original = imageSuffix ? CreateXboxArgbImage() : CreateXboxArgbDictionary(unsupported: true);
        var input = Path.Combine(_directory, fileName);
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        Assert.True(imageSuffix ? XbxImgFile.Parse(original).Success : XbxTexFile.Parse(original).Success);
        var expected = fileName switch
        {
            "strict.img.xen" => XenImgFile.Parse(input),
            "strict.img.ps3" => Ps3ImgFile.Parse(input),
            "alctex.dat" => Thps4PcDatTextureFile.Parse(input),
            _ => NextGenTexFile.Parse(new FileSystemAssetSource(input), original)
        };
        Assert.False(expected.Success);
        Assert.False(string.IsNullOrWhiteSpace(expected.ErrorMessage));
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.xbx-family", new TextureExtractionRequest(new FileSystemAssetSource(input),
                fileName, fileName, TextureFileFormat.XbxTextureFamily, output, false, false, false,
                OutputStem: "planned"), token);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>A parsed nonempty Xbox dictionary with no decodable pixels retains the CLI's failure distinction.</summary>
    /// <returns>Completion after the registered route reports one unsupported texture without writing a PNG.</returns>
    [Fact]
    public async Task RegisteredXbxFamilyRejectsNonemptyUndecodableDictionary()
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateXboxArgbDictionary(unsupported: true);
        var input = Path.Combine(_directory, "unsupported.tex.xbx");
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.xbx-family", new TextureExtractionRequest(new FileSystemAssetSource(input),
                "unsupported.tex.xbx", "unsupported.tex.xbx", TextureFileFormat.XbxTextureFamily,
                output, false, false, false, OutputStem: "planned"), token);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.Equal("No decodable textures", result.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>An authored empty NGC dictionary remains successful under both family image and dictionary suffix policies.</summary>
    /// <param name="imageSuffix">Whether the original route treats the empty dictionary as a loose image.</param>
    /// <returns>Completion after zero-texture success and absence of manufactured output are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredXbxFamilyAcceptsEmptyDictionary(bool imageSuffix)
    {
        var token = TestContext.Current.CancellationToken;
        var original = new byte[32];
        original[0] = 1;
        original[1] = 8;
        var fileName = imageSuffix ? "empty.img.ngc" : "empty.tex.ngc";
        var input = Path.Combine(_directory, fileName);
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.xbx-family", new TextureExtractionRequest(new FileSystemAssetSource(input),
                fileName, fileName, TextureFileFormat.XbxTextureFamily, output, false, false, false,
                OutputStem: "planned"), token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>The path-based family route rejects a borrowed archive source before reading or disposing it.</summary>
    /// <returns>Completion after source authority is rejected without source access or output.</returns>
    [Fact]
    public async Task RegisteredXbxFamilyRejectsNonfilesystemSourceBeforeAccess()
    {
        using var source = new VideoConversionTestSource(null);
        var output = Path.Combine(_directory, "registered");
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var failure = await Assert.ThrowsAsync<ArgumentException>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>("texture.extract.xbx-family",
                new TextureExtractionRequest(source, "missing.img.xbx", "missing.img.xbx",
                    TextureFileFormat.XbxTextureFamily, output, false, false, false, OutputStem: "planned"),
                TestContext.Current.CancellationToken));

        Assert.Equal("entry", failure.ParamName);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Disposals);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>An unsafe explicit family stem fails before opening the original missing path or creating output.</summary>
    /// <param name="stem">The invalid empty or multi-component filename supplied by a rejected output plan.</param>
    /// <returns>Completion after plan admission fails without reading or writing any source bytes.</returns>
    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    public async Task RegisteredXbxFamilyRejectsUnsafeStemBeforeSourceAccess(string stem)
    {
        var input = Path.Combine(_directory, "missing.img.xbx");
        var output = Path.Combine(_directory, "registered");
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var failure = await Assert.ThrowsAsync<ArgumentException>(() =>
            registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>("texture.extract.xbx-family",
                new TextureExtractionRequest(new FileSystemAssetSource(input), "missing.img.xbx", "missing.img.xbx",
                    TextureFileFormat.XbxTextureFamily, output, false, false, false, OutputStem: stem),
                TestContext.Current.CancellationToken));

        Assert.Equal("entry", failure.ParamName);
        Assert.False(File.Exists(input));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
    }

    /// <summary>The PSX executable forwards stream, DDS and mip options while preserving decoded pixels and original source bytes.</summary>
    [Fact]
    public async Task RegisteredPsxPreservesFileStreamAndDdsOptions()
    {
        var original = CreateRectanglePsx();
        var input = Path.Combine(_directory, "model.psx");
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, TestContext.Current.CancellationToken);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "model.psx", "model.psx",
            TextureFileFormat.Psx, output, true, true, true, UseFileStream: true);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.psx", request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var pngPath = Path.Combine(output, "model", "model_0000002C.png");
        var ddsPath = Path.ChangeExtension(pngPath, ".dds");
        using var image = await Image.LoadAsync<Rgba32>(pngPath, TestContext.Current.CancellationToken);
        Assert.Equal((1, 2), (image.Width, image.Height));
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), image[0, 1]);
        var surface = DdsTestReader.ReadMainSurface(ddsPath);
        Assert.Equal(_registeredPsxPixels, surface.Pixels);
        Assert.False(File.Exists(Path.Combine(output, "model", "model_0000002C_mips.png")));
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
    }

    /// <summary>Registered next-generation dispatch preserves the original missing-input failure.</summary>
    [Fact]
    public void ConditionalNextGenRetainsLegacyMissingInputFailure()
    {
        var input = Path.Combine(_directory, "missing.tex.xen");
        var output = Path.Combine(_directory, "registered");
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), "missing.tex.xen",
            "missing.tex.xen", TextureFileFormat.NextGenTex, output, true, false, false);
        var original = Assert.Throws<FileNotFoundException>(() =>
            TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken));

        var actual = Assert.Throws<FileNotFoundException>(() =>
            TextureExtractionOperations.Execute(request, TestContext.Current.CancellationToken));

        Assert.Equal(original.FileName, actual.FileName);
        Assert.Equal(original.Message, actual.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The next-generation registration retains native Xenon pixels and conditional PS3 twin resolution.</summary>
    /// <param name="ps3">Whether the dictionary stores metadata with a separate VRAM twin rather than tiled Xenon pixels.</param>
    /// <returns>Completion after the real PNG pixels, names, original dictionary and applicable companion are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredNextGenPreservesPixelsAndConditionalCompanions(bool ps3)
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateNextGenArgbDictionary(ps3);
        var fileName = ps3 ? "sample.tex.ps3" : "sample.tex.xen";
        var input = Path.Combine(_directory, fileName);
        var output = Path.Combine(_directory, "registered");
        var companion = Path.Combine(_directory, "sample.tvx.ps3");
        byte[] vram = [255, 10, 20, 30];
        await File.WriteAllBytesAsync(input, original, token);
        if (ps3) { await File.WriteAllBytesAsync(companion, vram, token); }
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var descriptor = registry.Find("texture.extract.next-gen-tex");
        Assert.NotNull(descriptor);
        Assert.Empty(descriptor.RequiredDependencies);
        var request = new TextureExtractionRequest(new FileSystemAssetSource(input), fileName, fileName,
            TextureFileFormat.NextGenTex, output, false, true, true);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            descriptor.Id, request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(1, result.TexturesWritten);
        var destination = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(output, "sample", "12345678.png"), destination);
        using var image = await Image.LoadAsync<Rgba32>(destination, token);
        Assert.Equal((1, 1), (image.Width, image.Height));
        Assert.Equal(new Rgba32(10, 20, 30, 255), image[0, 0]);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
        if (ps3) { Assert.Equal(vram, await File.ReadAllBytesAsync(companion, token)); }
        else { Assert.False(File.Exists(companion)); }
    }

    /// <summary>A registered PS3 dictionary without its optional pixel twin remains one successful metadata-only record.</summary>
    /// <returns>Completion after unchanged result accounting and absence of manufactured pixel outputs are verified.</returns>
    [Fact]
    public async Task RegisteredNextGenPreservesMetadataOnlyPs3Result()
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateNextGenArgbDictionary(ps3: true);
        var input = Path.Combine(_directory, "sample.tex.ps3");
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);

        var result = await registry.ExecuteAsync<TextureExtractionRequest, TextureExtractionResult>(
            "texture.extract.next-gen-tex", new TextureExtractionRequest(new FileSystemAssetSource(input),
                "sample.tex.ps3", "sample.tex.ps3", TextureFileFormat.NextGenTex, output, true, false, false), token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.TotalTextures);
        Assert.Equal(0, result.TexturesWritten);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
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

    /// <summary>Reuses the CLI test's literal 36-byte Xbox image layout with one BGRA pixel.</summary>
    /// <returns>The complete one-pixel image decoding to RGBA 17,34,51,255.</returns>
    private static byte[] CreateXboxArgbImage()
    {
        var data = new byte[36];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        new byte[] { 0x33, 0x22, 0x11, 0xFF }.CopyTo(data, 32);
        return data;
    }

    /// <summary>Reuses the CLI tests' one-record Xbox dictionary with a literal BGRA pixel or unsupported DXT revision.</summary>
    /// <param name="unsupported">Whether revision 99 deliberately retains metadata with no decoded pixel surface.</param>
    /// <returns>A complete 48-byte raw dictionary or its 44-byte metadata-only unsupported variant.</returns>
    private static byte[] CreateXboxArgbDictionary(bool unsupported = false)
    {
        var data = new byte[unsupported ? 44 : 48];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x12345678);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), unsupported ? 99u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), unsupported ? 0u : 4u);
        if (!unsupported) { new byte[] { 0x33, 0x22, 0x11, 0xFF }.CopyTo(data, 44); }
        return data;
    }

    /// <summary>Reproduces the existing next-generation tests' bounded one-pixel ARGB layouts without a production writer.</summary>
    /// <param name="ps3">Selects PS3 metadata with a four-byte external allocation or Xenon's 4 KiB tiled allocation.</param>
    /// <returns>The complete validated dictionary; Xenon stores a literal pixel that decodes to RGBA 10,20,30,255.</returns>
    private static byte[] CreateNextGenArgbDictionary(bool ps3)
    {
        var table = ps3 ? 0x28 : 0x20;
        var recordSize = ps3 ? 48 : 32;
        var auxiliarySize = ps3 ? 24 : 40;
        var dataStart = table + recordSize + auxiliarySize;
        var data = new byte[ps3 ? dataStart : 8192];
        BinaryPrimitives.WriteUInt32BigEndian(data, 0xFACECAA7);
        data[4] = ps3 ? (byte)2 : (byte)1;
        data[5] = ps3 ? (byte)0x24 : (byte)0x1C;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)table);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), (uint)dataStart);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), data[5]);
        data.AsSpan(data[5], table - data[5]).Fill(0xEF);
        data[table] = (byte)(recordSize / 4);
        data[table + 1] = (byte)recordSize;
        data[table + 3] = ps3 ? (byte)0x85 : (byte)6;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(table + 4), 0x12345678);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(table + 8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(table + 10), 1);
        if (ps3)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1C), (uint)data.Length);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(table + 32), 4);
            data[table + recordSize] = 0x85;
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(table + 28), 4096);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(table + recordSize + auxiliarySize - 20),
                6u | (2u << 6));
            new byte[] { 30, 20, 10, 255 }.CopyTo(data.AsSpan(4096 + XenosTiling.SubTileBlockOffset * 4));
        }
        return data;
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

    /// <summary>Delegates the actual image source while exposing the alias-metadata boundary after decoding.</summary>
    /// <param name="source">The borrowed source whose real cursor and lifetime counters remain observable.</param>
    /// <param name="beforePath">Cancels only after the real opened cursor has closed successfully.</param>
    private sealed class LateCancellationImageSource(WavePassThroughTestSource source, Action beforePath)
        : AssetSource, IDisposable
    {
        /// <summary>Gets the exact alias-metadata access count.</summary>
        internal int PathReads { get; private set; }

        /// <inheritdoc />
        public override string DisplayName => source.DisplayName;

        /// <inheritdoc />
        public override string EntryName => source.EntryName;

        /// <inheritdoc />
        public override string? FileSystemPath
        {
            get
            {
                PathReads++;
                beforePath();
                return source.FileSystemPath;
            }
        }

        /// <inheritdoc />
        public override byte[] ReadBytes() => source.ReadBytes();

        /// <inheritdoc />
        public override Stream OpenRead(CancellationToken cancellationToken = default) => source.OpenRead(cancellationToken);

        /// <inheritdoc />
        public override bool CompanionExists(string nameWithExtension) => source.CompanionExists(nameWithExtension);

        /// <inheritdoc />
        public override byte[]? TryReadCompanion(string nameWithExtension) => source.TryReadCompanion(nameWithExtension);

        /// <inheritdoc />
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => source.TryReadCompanion(stem, extensions, subdirs);

        /// <summary>Retires the caller-owned fixture source only when the test scope ends.</summary>
        public void Dispose() => source.Dispose();
    }

    /// <summary>Removes only this test's verified synthetic fixture directory, rejecting unexpected paths or links.</summary>
    public void Dispose()
    {
        TestDirectoryCleanup.Delete(_directory, _outputRoot, "texture-operation-");
    }
}

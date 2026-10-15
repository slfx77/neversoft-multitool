// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Texture.Ngc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Checks the real portable texture batch adapter's recovery, cancellation, output options and partial accounting.</summary>
public sealed class TextureBatchExtractionOperationTests : IDisposable
{
    private const string Prefix = "texture-batch-operation-";
    private readonly string _root;
    private readonly string _directory;

    /// <summary>Creates one bounded fixture directory beneath the actual checkout's TestOutput root.</summary>
    public TextureBatchExtractionOperationTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the texture test checkout.");
        }
        _root = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_root, Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>A read failure, including foreign cancellation, becomes the existing failed row and retains its original exception.</summary>
    /// <param name="foreignCancellation">Whether the failure carries a token different from the live worker's token.</param>
    /// <returns>Completion after unchanged row accounting without output or borrowed-source retirement.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItemFailureRetainsOriginalExceptionAndFailedRow(bool foreignCancellation)
    {
        using var foreign = new CancellationTokenSource();
        await foreign.CancelAsync();
        Exception expected = foreignCancellation
            ? new OperationCanceledException("Foreign codec cancellation.", foreign.Token)
            : new IOException("Original texture read failed.");
        var marker = new object();
        expected.Data["TextureBatch.Original"] = marker;
        using var source = new TextureBatchExtractionTestSource("broken.tex.ngc", () => throw expected);
        var output = Path.Combine(_directory, "not-created");
        var request = new TextureExtractionRequest(source, source.EntryName, "nested/broken.tex.ngc",
            TextureFileFormat.NgcTex, output, true, true, true);

        var attempt = await new TextureBatchExtractionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.Same(expected, attempt.Failure);
        Assert.NotNull(attempt.Failure);
        Assert.Same(marker, attempt.Failure.Data["TextureBatch.Original"]);
        Assert.Equal(new TextureExtractionResult(0, 0, false, false, expected.Message), attempt.Result);
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Cancellation thrown after the worker token is canceled reaches the caller as the same exception and token.</summary>
    /// <returns>Completion after exact cancellation identity is observed without creating a failed row or output.</returns>
    [Fact]
    public async Task OwnWorkerCancellationPreservesOriginalExceptionAndToken()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException(cancellation.Token);
        using var source = new TextureBatchExtractionTestSource("cancel.tex.ngc", () =>
        {
            cancellation.Cancel();
            throw expected;
        });
        var output = Path.Combine(_directory, "not-created");
        var request = new TextureExtractionRequest(source, source.EntryName, source.EntryName,
            TextureFileFormat.NgcTex, output, true, false, false);

        var actual = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new TextureBatchExtractionOperation().ExecuteAsync(request, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Successful and skipped PNG returns preserve pixels, archive-relative output policy and ordinary scalar counts.</summary>
    /// <param name="createSubdirectories">Whether the original archive-relative path belongs beneath the output root.</param>
    /// <returns>Completion after the first image writes and a repeated export preserves the existing output byte for byte.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageSuccessAndSkipPreserveOutputPathAndPixels(bool createSubdirectories)
    {
        var color = new Rgba32(17, 61, 123, 128);
        var original = CreatePng(color);
        using var source = new TextureBatchExtractionTestSource("same.png", () => original);
        var output = Path.Combine(_directory, "images");
        var request = new TextureExtractionRequest(source, source.EntryName, "bundle.zip::textures/same.png",
            TextureFileFormat.StandardImage, output, createSubdirectories, true, true);
        var operation = new TextureBatchExtractionOperation();

        var written = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var destination = createSubdirectories
            ? Path.Combine(output, "bundle.zip", "textures", "same.png")
            : Path.Combine(output, "same.png");
        Assert.Null(written.Failure);
        Assert.Equal(new TextureExtractionResult(1, 1, false, true), written.Result);
        using var image = await Image.LoadAsync<Rgba32>(destination, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (image.Width, image.Height));
        Assert.Equal(color, image[0, 0]);
        var firstOutput = await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken);
        var skipped = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);
        Assert.Null(skipped.Failure);
        Assert.Equal(new TextureExtractionResult(1, 0, true, true), skipped.Result);
        Assert.Equal(firstOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        Assert.Equal(2, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Ordinary parser failures retain the old GUI tuple's counts and flags without promoting its normal diagnostic to an exception.</summary>
    /// <returns>Completion after both the existing format result and the batch adapter's unchanged GUI projection are observed.</returns>
    [Fact]
    public async Task OrdinaryParserFailurePreservesTupleProjection()
    {
        var data = NgcTexTestBuilder.CreateDictionary(0, 0);
        using var source = new TextureBatchExtractionTestSource("malformed.tex.ngc", () => data);
        var output = Path.Combine(_directory, "not-created");
        var request = new TextureExtractionRequest(source, source.EntryName, source.EntryName,
            TextureFileFormat.NgcTex, output, true, false, false, OutputStem: "planned");
        var original = TextureExtractionOperations.Execute(request, TestContext.Current.CancellationToken);
        Assert.False(original.Success);
        Assert.False(string.IsNullOrWhiteSpace(original.ErrorMessage));

        var attempt = await new TextureBatchExtractionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.Null(attempt.Failure);
        Assert.Equal(new TextureExtractionResult(0, 0, false, false), attempt.Result);
        Assert.Equal(2, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The registered parallel route retains original occurrences and confirmed successful outputs across mixed item failures and skips.</summary>
    /// <returns>Completion after actual NGC and PNG outputs validate alongside unchanged partial batch accounting.</returns>
    [Fact]
    public async Task RegisteredParallelBatchPreservesSuccessfulOutputsAndPartialResults()
    {
        var output = Path.Combine(_directory, "batch");
        Directory.CreateDirectory(output);
        var existing = CreatePng(new Rgba32(0, 0, 255, 255));
        var existingPath = Path.Combine(output, "already.png");
        await File.WriteAllBytesAsync(existingPath, existing, TestContext.Current.CancellationToken);
        var valid = NgcTexTestBuilder.CreateDictionary();
        var malformed = NgcTexTestBuilder.CreateDictionary(0, 0);
        var expectedFailure = new IOException("One original occurrence cannot be read.");
        using var validSource = new TextureBatchExtractionTestSource("original.tex.ngc", () => valid);
        using var failedSource = new TextureBatchExtractionTestSource("missing.tex.ngc", () => throw expectedFailure);
        using var skippedSource = new TextureBatchExtractionTestSource("already.png", () => existing);
        using var malformedSource = new TextureBatchExtractionTestSource("malformed.tex.ngc", () => malformed);
        TextureExtractionRequest[] requests =
        [
            new(validSource, validSource.EntryName, "models/original.tex.ngc", TextureFileFormat.NgcTex,
                output, true, false, false, OutputStem: "planned"),
            new(failedSource, failedSource.EntryName, "models/missing.tex.ngc", TextureFileFormat.NgcTex,
                output, true, false, false),
            new(skippedSource, skippedSource.EntryName, skippedSource.EntryName, TextureFileFormat.StandardImage,
                output, false, false, false),
            new(malformedSource, malformedSource.EntryName, malformedSource.EntryName, TextureFileFormat.NgcTex,
                output, true, false, false)
        ];
        var registry = new CapabilityRegistry();
        TextureExtractionOperations.Register(registry);
        var result = await registry.ExecuteAsync<ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>,
            ParallelOperationResult<TextureExtractionRequest, TextureExtractionAttempt>>(
            TextureExtractionOperations.ParallelBatchId,
            new ParallelOperationRequest<TextureExtractionRequest, TextureExtractionAttempt>(requests, 2),
            TestContext.Current.CancellationToken);

        Assert.Null(result.ExecutionFailure);
        Assert.Equal(4, result.ReturnedCount);
        Assert.Equal(4, result.ProcessedCount);
        for (var index = 0; index < requests.Length; index++)
        {
            Assert.Equal(index, result.Results[index].Index);
            Assert.Same(requests[index], result.Results[index].Input);
        }
        Assert.Equal(new TextureExtractionResult(1, 1, false, true), result.Results[0].Result.Result);
        Assert.Null(result.Results[0].Result.Failure);
        Assert.Same(expectedFailure, result.Results[1].Result.Failure);
        Assert.Equal(new TextureExtractionResult(0, 0, false, false, expectedFailure.Message), result.Results[1].Result.Result);
        Assert.Equal(new TextureExtractionResult(1, 0, true, true), result.Results[2].Result.Result);
        Assert.Null(result.Results[2].Result.Failure);
        Assert.Equal(new TextureExtractionResult(0, 0, false, false), result.Results[3].Result.Result);
        Assert.Null(result.Results[3].Result.Failure);
        var destination = Assert.Single(Directory.GetFiles(Path.Combine(output, "planned"), "*.png"));
        using var image = await Image.LoadAsync<Rgba32>(destination, TestContext.Current.CancellationToken);
        Assert.Equal((4, 4), (image.Width, image.Height));
        Assert.Equal(new Rgba32(255, 0, 0, 255), image[0, 0]);
        Assert.Equal(existing, await File.ReadAllBytesAsync(existingPath, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.False(Directory.Exists(Path.Combine(output, "original")));
        Assert.Equal((1, 1, 1, 1), (validSource.Reads, failedSource.Reads, skippedSource.Reads, malformedSource.Reads));
        Assert.False(validSource.Disposed || failedSource.Disposed || skippedSource.Disposed || malformedSource.Disposed);
    }

    /// <summary>Encodes one independently known RGBA pixel with valid PNG framing.</summary>
    /// <param name="color">The exact pixel expected after export.</param>
    /// <returns>The bounded original encoded image.</returns>
    private static byte[] CreatePng(Rgba32 color)
    {
        using var image = new Image<Rgba32>(1, 1, color);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    /// <summary>Removes only this test instance's guarded synthetic output directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _root, Prefix);
}

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises bounded encoded-video staging through the existing path converter and publication seams.</summary>
public sealed class EncodedVideoSourceStreamTests
{
    /// <summary>A small encoded-input sentinel spanning more than two Shared copy buffers.</summary>
    private static readonly byte[] _inputBytes = BuildInput();

    /// <summary>A recognizable MP4 file-type box for the existing converter's output admission.</summary>
    private static readonly byte[] _mp4Bytes = BuildMp4();

    /// <summary>The prior output that a failed conversion must preserve.</summary>
    private static readonly byte[] _previousOutput = [0xAA, 0xBB, 0xCC, 0xDD];

    /// <summary>Retains original naming, maps, progress and token through real staged path conversion.</summary>
    /// <param name="fileName">The original SFD/Bink name, including its archive-relative directory.</param>
    /// <param name="explicitStem">Whether the existing batch planner supplied a collision-safe stem.</param>
    [Theory]
    [InlineData("nested/INTRO.sfd", false)]
    [InlineData("nested/INTRO.sfd", true)]
    [InlineData("voices/INTRO.BIK", false)]
    [InlineData("voices/INTRO.BIK", true)]
    public async Task PathConversion_PreservesOriginalNamingMappingsAndOwnership(string fileName, bool explicitStem)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        using var source = new EncodedVideoTestSource(cursor, fileName);
        var progress = new Progress<double>();
        string? privateInput = null;
        SfdConvertResult? converted = null;
        var expectedStem = explicitStem ? "collision_safe_2" : "INTRO";
        var token = TestContext.Current.CancellationToken;
        var result = await VideoConversionOperation.ConvertEncodedSourceAsync(source, fileName, directory.Path,
            progress, explicitStem ? expectedStem : null,
            convert: (path, output, stem, forwardedProgress, forwardedToken) =>
            {
                privateInput = path;
                Assert.Equal("input.bin", Path.GetFileName(path));
                Assert.Equal(directory.Path, output);
                Assert.Equal(expectedStem, stem);
                Assert.Same(progress, forwardedProgress);
                Assert.Equal(token, forwardedToken);
                Assert.Equal(1, cursor.DisposalAttempts);
                Assert.Equal(0, source.Disposals);
                AssertInput(path);
                converted = ConvertWithExistingSeams(path, output, stem, forwardedProgress, forwardedToken);
                Assert.True(File.Exists(path));
                return converted;
            }, cancellationToken: token);

        Assert.Same(converted, result);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Path.Combine(directory.Path, expectedStem + ".mp4"), result.OutputPath);
        Assert.Equal(_mp4Bytes, await File.ReadAllBytesAsync(result.OutputPath!, token));
        Assert.NotNull(privateInput);
        Assert.False(File.Exists(privateInput));
        Assert.False(Directory.Exists(Path.GetDirectoryName(privateInput)));
        Assert.Equal(1, source.Opens);
        Assert.Equal(token, source.OpenToken);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(0, source.Disposals);
        Assert.Equal(_inputBytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, cursor.MetadataReads);
    }

    /// <summary>Accepts unknown-length sources without consulting declared lengths or introducing the poster budget.</summary>
    /// <param name="seekable">Whether the source advertises seek access; staging itself must not query it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceMetadata_IsNotRequiredForBoundedCopy(bool seekable)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(_inputBytes, seekable);
        using var source = new EncodedVideoTestSource(cursor, "intro.sfd");
        var result = await VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName,
            directory.Path, convert: ConvertWithExistingSeams, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(1, cursor.DisposalAttempts);
    }

    /// <summary>Preserves failed or canceled converter results and the prior destination after real path dispatch.</summary>
    /// <param name="cancelDuringProbe">Whether the existing converter observes cancellation before its runner starts.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConverterFailure_PreservesResultAndExistingDestination(bool cancelDuringProbe)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        using var source = new EncodedVideoTestSource(cursor, "intro.bik");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var outputPath = Path.Combine(directory.Path, "intro.mp4");
        await File.WriteAllBytesAsync(outputPath, _previousOutput, TestContext.Current.CancellationToken);
        string? privateInput = null;
        SfdConvertResult? converted = null;
        var result = await VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, directory.Path,
            convert: (path, output, stem, progress, token) =>
            {
                privateInput = path;
                converted = RunPathConverter(path, output, stem, progress, true,
                    _ =>
                    {
                        if (cancelDuringProbe)
                        {
                            cancellation.Cancel();
                        }
                    }, token);
                return converted;
            }, cancellationToken: cancellation.Token);
        Assert.Same(converted, result);
        Assert.False(result.Success);
        Assert.Equal(cancelDuringProbe ? "Cancelled" : "synthetic runner failure", result.ErrorMessage);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
        Assert.NotNull(privateInput);
        Assert.False(File.Exists(privateInput));
        Assert.Equal(1, cursor.DisposalAttempts);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Cancellation before admission never opens the source or invokes conversion.</summary>
    [Fact]
    public async Task PreCanceled_DoesNotOpenOriginalSource()
    {
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        using var source = new EncodedVideoTestSource(cursor, "intro.sfd");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, "unused",
                convert: RejectConversion, cancellationToken: cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Mid-copy cancellation stops admission and closes the acquired cursor with the original token.</summary>
    [Fact]
    public async Task CanceledCopy_DoesNotLaunchConverter()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new EncodedVideoTestCursor(_inputBytes) { AfterFirstRead = cancellation.Cancel };
        using var source = new EncodedVideoTestSource(cursor, "intro.sfd");
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, "unused",
                convert: RejectConversion, cancellationToken: cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, cursor.DisposalAttempts);
        Assert.Equal(64 * 1024, cursor.BytesRead);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Opening failures preserve their exact exception without acquiring or retiring the original source owner.</summary>
    [Fact]
    public async Task OpenFailure_PreservesOriginalException()
    {
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        var expected = new IOException("synthetic open failure");
        using var source = new EncodedVideoTestSource(cursor, "intro.bik") { OpenFailure = expected };
        var error = await Assert.ThrowsAsync<IOException>(() =>
            VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, "unused",
                convert: RejectConversion, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Same(expected, error);
        Assert.Equal(0, cursor.DisposalAttempts);
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Read errors retain their identity when cursor cleanup succeeds or independently fails.</summary>
    /// <param name="failCleanup">Whether the first cursor retirement attempt also fails.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadFailure_PreservesPrimaryAndRetirement(bool failCleanup)
    {
        var expected = new IOException("synthetic read failure");
        var cleanup = new IOException("synthetic close failure");
        using var cursor = new EncodedVideoTestCursor(_inputBytes)
            { ReadFailure = expected, FirstCleanupFailure = failCleanup ? cleanup : null };
        using var source = new EncodedVideoTestSource(cursor, "intro.sfd");
        var error = await Assert.ThrowsAsync<IOException>(() =>
            VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, "unused",
                convert: RejectConversion, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Same(expected, error);
        Assert.Equal(1, cursor.DisposalAttempts);
        if (failCleanup)
        {
            Assert.Same(cleanup, error.Data["MediaProcessInputFile.CleanupFailure"]);
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(error.Data[VideoConversionOperation.InputRetirementDataKey]);
            await owner.DisposeAsync();
            Assert.Equal(2, cursor.DisposalAttempts);
        }
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>A failed original-cursor close prevents process launch and retains the independent prepared input.</summary>
    [Fact]
    public async Task CursorCleanupFailure_RetainsPreparedInputUntilOrderedRetry()
    {
        var expected = new IOException("synthetic close failure");
        using var cursor = new EncodedVideoTestCursor(_inputBytes) { FirstCleanupFailure = expected };
        using var source = new EncodedVideoTestSource(cursor, "intro.bik");
        var error = await Assert.ThrowsAsync<IOException>(() =>
            VideoConversionOperation.ConvertEncodedSourceAsync(source, source.EntryName, "unused",
                convert: RejectConversion, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Same(expected, error);
        var path = Assert.IsType<string>(error.Data[VideoConversionOperation.PreparedInputPathDataKey]);
        Assert.True(File.Exists(path));
        AssertInput(path);
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(error.Data[VideoConversionOperation.InputRetirementDataKey]);
        await owner.DisposeAsync();
        Assert.Equal(2, cursor.DisposalAttempts);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.Equal(0, source.Disposals);
    }

    /// <summary>Cleanup cannot disappear after a returned result; confirmed outputs remain available in the failure.</summary>
    /// <param name="conversionFails">Whether the existing converter returns an ordinary runner failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedCleanupFailure_RetainsNormalConversionResult(bool conversionFails)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        using var source = new EncodedVideoTestSource(cursor, "intro.sfd");
        var outputPath = Path.Combine(directory.Path, "intro.mp4");
        await File.WriteAllBytesAsync(outputPath, _previousOutput, TestContext.Current.CancellationToken);
        string? extraPath = null;
        SfdConvertResult? converted = null;
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(() => VideoConversionOperation.ConvertEncodedSourceAsync(
                source, source.EntryName, directory.Path,
                convert: (path, output, stem, progress, token) =>
                {
                    extraPath = Path.Combine(Path.GetDirectoryName(path)!, "foreign-owner.txt");
                    WriteFixtureFile(extraPath, _previousOutput);
                    converted = RunPathConverter(path, output, stem, progress, conversionFails, null, token);
                    return converted;
                }, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Same(converted, error.Data[VideoConversionOperation.ConversionResultDataKey]);
            Assert.NotNull(converted);
            Assert.Equal(!conversionFails, converted.Success);
            Assert.Equal(conversionFails ? "synthetic runner failure" : null, converted.ErrorMessage);
            Assert.Equal(conversionFails ? _previousOutput : _mp4Bytes,
                await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
            Assert.IsAssignableFrom<IAsyncDisposable>(error.Data[VideoConversionOperation.InputRetirementDataKey]);
            Assert.NotNull(extraPath);
            Assert.True(File.Exists(extraPath));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.Equal(0, source.Disposals);
        }
        finally
        {
            RemoveFaultSentinel(extraPath);
        }
    }

    /// <summary>A throwing real probe retains its primary error if prepared-input directory cleanup also fails.</summary>
    [Fact]
    public async Task ProbeAndCleanupFailure_PreserveOriginalExceptionAndOwner()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(_inputBytes);
        using var source = new EncodedVideoTestSource(cursor, "intro.bik");
        var expected = new IOException("synthetic probe failure");
        string? extraPath = null;
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(() => VideoConversionOperation.ConvertEncodedSourceAsync(
                source, source.EntryName, directory.Path,
                convert: (path, output, stem, progress, token) => RunPathConverter(path, output, stem, progress,
                    false, retained =>
                    {
                        extraPath = Path.Combine(Path.GetDirectoryName(retained)!, "foreign-owner.txt");
                        WriteFixtureFile(extraPath, _previousOutput);
                        throw expected;
                    }, token), cancellationToken: TestContext.Current.CancellationToken));
            Assert.Same(expected, error);
            Assert.IsAssignableFrom<IOException>(error.Data["MediaProcessInputFile.CleanupFailure"]);
            Assert.IsAssignableFrom<IAsyncDisposable>(error.Data[VideoConversionOperation.InputRetirementDataKey]);
            Assert.False(error.Data.Contains(VideoConversionOperation.ConversionResultDataKey));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.Equal(0, source.Disposals);
        }
        finally
        {
            RemoveFaultSentinel(extraPath);
        }
    }

    /// <summary>Calls the existing path converter without an installed codec tool.</summary>
    /// <param name="path">The actual protected private input.</param><param name="output">The fixture destination.</param>
    /// <param name="stem">The original planned stem.</param><param name="progress">The unchanged progress callback.</param>
    /// <param name="token">The existing caller token.</param><returns>The real converter's staged publication result.</returns>
    private static SfdConvertResult ConvertWithExistingSeams(string path, string output, string stem,
        IProgress<double>? progress, CancellationToken token) => RunPathConverter(path, output, stem, progress, false, null, token);

    /// <summary>Exercises the real probe/runner dispatch, complete audio maps and output publication.</summary>
    /// <param name="path">The protected input read by probe and runner.</param><param name="output">The destination.</param>
    /// <param name="stem">The original stem.</param><param name="progress">The unchanged callback.</param>
    /// <param name="fails">Whether the synthetic runner rejects its output.</param>
    /// <param name="beforeProbe">Optional deterministic cancellation or fault inside the original probe seam.</param>
    /// <param name="token">The original token.</param>
    /// <returns>The unchanged result from the real converter.</returns>
    private static SfdConvertResult RunPathConverter(string path, string output, string stem,
        IProgress<double>? progress, bool fails, Action<string>? beforeProbe, CancellationToken token)
    {
        return SfdConverter.ConvertToMp4(path, output, () => "synthetic-ffmpeg",
            retained =>
            {
                Assert.Equal(path, retained);
                AssertInput(retained);
                beforeProbe?.Invoke(retained);
                return new SfdProbeResult { Duration = TimeSpan.FromSeconds(2), Width = 16, Height = 16 };
            }, (_, arguments, stagedOutput, duration, forwardedProgress, forwardedToken, stdinData) =>
            {
                Assert.Equal(new[] { "-y", "-i", path, "-map", "0:v:0?", "-map", "0:a?",
                    "-c:v", "libx264", "-preset", "fast", "-crf", "23", "-pix_fmt", "yuv420p",
                    "-movflags", "+faststart", "-c:a", "aac", "-b:a", "192k", stagedOutput }, arguments);
                Assert.Null(stdinData);
                Assert.Equal(2d, duration);
                Assert.Same(progress, forwardedProgress);
                Assert.Equal(token, forwardedToken);
                AssertInput(path);
                WriteFixtureFile(stagedOutput, _mp4Bytes);
                return new SfdConvertResult { Success = !fails, ErrorMessage = fails ? "synthetic runner failure" : null };
            }, progress, outputStem: stem, cancellationToken: token);
    }

    /// <summary>Rejects conversion when source admission or source-cursor retirement must fail first.</summary>
    /// <param name="path">Unused input.</param><param name="output">Unused output.</param><param name="stem">Unused stem.</param>
    /// <param name="progress">Unused progress.</param><param name="token">Unused token.</param>
    /// <returns>No result.</returns><exception cref="InvalidOperationException">Always thrown for an unexpected invocation.</exception>
    private static SfdConvertResult RejectConversion(string path, string output, string stem,
        IProgress<double>? progress, CancellationToken token) => throw new InvalidOperationException("Converter must not run.");

    /// <summary>Verifies the complete borrowed payload through a synchronous path-only converter seam.</summary>
    /// <param name="path">The prepared input that must remain readable during conversion.</param>
    private static void AssertInput(string path)
    {
        using var input = File.OpenRead(path);
        var bytes = new byte[_inputBytes.Length];
        input.ReadExactly(bytes);
        Assert.Equal(-1, input.ReadByte());
        Assert.Equal(_inputBytes, bytes);
    }

    /// <summary>Writes small fixture bytes inside the synchronous existing runner/probe seams.</summary>
    /// <param name="path">The exact fixture or converter-owned output.</param><param name="bytes">The bounded sentinel.</param>
    private static void WriteFixtureFile(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
    }

    /// <summary>Retires only the injected unexpected file and its now-empty private directory.</summary>
    /// <param name="extraPath">The exact sentinel created inside this test's returned private input directory.</param>
    private static void RemoveFaultSentinel(string? extraPath)
    {
        if (extraPath is null)
        {
            return;
        }
        File.Delete(extraPath);
        Directory.Delete(Path.GetDirectoryName(extraPath)!, false);
    }

    /// <summary>Creates a bounded non-PSMF input whose exact bytes must survive staging.</summary>
    /// <returns>The immutable fixture bytes.</returns>
    private static byte[] BuildInput()
    {
        var bytes = new byte[2 * 64 * 1024 + 7];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(index % 251);
        }
        return bytes;
    }

    /// <summary>Creates only the MP4 syntax required by the existing publication gate, without claiming codec fidelity.</summary>
    /// <returns>A recognizable file-type box.</returns>
    private static byte[] BuildMp4()
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
        "ftyp"u8.CopyTo(bytes.AsSpan(4));
        "isom"u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 0x200);
        "isommp42"u8.CopyTo(bytes.AsSpan(16));
        return bytes;
    }
}

using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks exact output-stage ownership and prior-destination preservation across retirement failures.</summary>
public sealed class TransactionalOutputRetirementTests : IDisposable
{
    private readonly string _directory;
    private readonly string _outputRoot;
    private readonly string _outputPath;
    private readonly string _sourcePath;

    /// <summary>Creates two tiny distinct files in a uniquely owned checkout-local test directory.</summary>
    public TransactionalOutputRetirementTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }

        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "transactional-retirement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _sourcePath = Path.Combine(_directory, "source.bin");
        _outputPath = Path.Combine(_directory, "output.bin");
        File.WriteAllBytes(_sourcePath, [1, 2, 3]);
        File.WriteAllBytes(_outputPath, [4, 5, 6]);
    }

    /// <summary>Removes only this fixture's directory after checking it remains beneath the checkout's test output root.</summary>
    public void Dispose()
    {
        var relative = Path.GetRelativePath(_outputRoot, _directory);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
#pragma warning disable S3877 // A failed scope guard must stop recursive fixture cleanup outside its owned TestOutput root.
            throw new InvalidOperationException("The transaction fixture escaped its test output root.");
#pragma warning restore S3877
        }
        Directory.Delete(_directory, true);
    }

    /// <summary>One explicit successful cleanup attempt preserves the exact original error without leaving a pending text marker.</summary>
    [Fact]
    public void TextOutputRetryPreservesOriginalFailureAfterNormalRetirement()
    {
        var output = new TransactionalOutputRetirementTestOwner();
        var primary = new IOException("Original text publication failure.");
        primary.Data[StagedStreamExport.OutputRetirementDataKey] = output;

        var failure = Assert.Throws<IOException>(() => TransactionalOutputFile.ExecuteTextOutputWithRetirement(
            () => Task.FromException(primary)));

        Assert.Same(primary, failure);
        Assert.Equal((1, 1), (output.Attempts, output.CompletedRetirements));
        Assert.Null(TransactionalOutputFile.GetPendingTextRetirement(failure));
        Assert.Null(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Null(failure.Data[TransactionalOutputFile.TextCleanupFailureDataKey]);
    }

    /// <summary>Failed cleanup keeps the same complete failure and output-only owner available to both existing hosts, deduplicating aggregate markers.</summary>
    /// <param name="aggregate">Whether the same raw output prerequisite occurs in two aggregate children.</param>
    /// <returns>Completion after the existing Texture retirement projection successfully retries the exact owner.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextOutputRetryRetainsFailedOwnerForExistingHosts(bool aggregate)
    {
        var permitRetirement = false;
        var cleanup = new IOException("The exact text stage remains busy.");
        var output = new TransactionalOutputRetirementTestOwner(() =>
        {
            if (!permitRetirement)
            {
                throw cleanup;
            }
            return ValueTask.CompletedTask;
        });
        var original = new IOException("Original text publication failure.");
        original.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        Exception primary = original;
        if (aggregate)
        {
            var second = new IOException("Independent temporary cleanup failed.");
            second.Data[StagedStreamExport.OutputRetirementDataKey] = output;
            primary = new AggregateException("Complete staging failure.", original, second);
        }
        try
        {
            var failure = Assert.ThrowsAny<Exception>(() => TransactionalOutputFile.ExecuteTextOutputWithRetirement(
                () => Task.FromException(primary)));

            Assert.Same(primary, failure);
            Assert.Same(cleanup, failure.Data[TransactionalOutputFile.TextCleanupFailureDataKey]);
            var pending = Assert.IsType<MediaInputOwner>(TransactionalOutputFile.GetPendingTextRetirement(failure));
            Assert.Same(pending, failure.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Equal((1, 0), (output.Attempts, output.CompletedRetirements));
            var textureHost = Assert.IsAssignableFrom<IAsyncDisposable>(TextureSourceDecoding.GetInputRetirement(failure));
            permitRetirement = true;
            await textureHost.DisposeAsync();
            Assert.Equal((2, 1), (output.Attempts, output.CompletedRetirements));
            await pending.DisposeAsync();
            Assert.Equal((2, 1), (output.Attempts, output.CompletedRetirements));
        }
        finally
        {
            permitRetirement = true;
            if (TransactionalOutputFile.GetPendingTextRetirement(primary) is { } pending)
            {
                await pending.DisposeAsync();
            }
        }
    }

    /// <summary>A held writer prerequisite keeps the stage until actual retirement completes, without replacing prior output.</summary>
    [Fact]
    public async Task HeldPrerequisiteKeepsStageUntilItsRetirementCompletes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? stage = null;
        var prerequisite = new TransactionalOutputRetirementTestOwner(async () =>
        {
            Assert.True(File.Exists(stage));
            entered.TrySetResult();
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
        });
        var expected = new InvalidDataException("Writer retirement remains pending.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        try
        {
            var failure = Assert.Throws<InvalidDataException>(() => TransactionalOutputFile.WriteTransactionallyOwned(
                _outputPath, [_sourcePath], path =>
                {
                    stage = path;
                    File.WriteAllBytes(path, [7, 8, 9]);
                    throw expected;
                }, TestContext.Current.CancellationToken));
            Assert.Same(expected, failure);
            var retirement = Assert.IsType<MediaInputOwner>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Equal(_directory, Path.GetDirectoryName(stage));
            var retiring = retirement.DisposeAsync().AsTask();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.True(File.Exists(stage));
            Assert.Equal(0, prerequisite.CompletedRetirements);
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(_outputPath,
                TestContext.Current.CancellationToken));

            release.TrySetResult();
            await retiring;
            Assert.False(File.Exists(stage));
            Assert.Equal(1, prerequisite.CompletedRetirements);
            Assert.True(Directory.Exists(_directory));
            await retirement.DisposeAsync();
            Assert.Equal(1, prerequisite.Attempts);
        }
        finally
        {
            release.TrySetResult();
            if (expected.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable retained)
            {
                await retained.DisposeAsync();
            }
        }
    }

    /// <summary>A failed writer prerequisite leaves the exact stage available and retry resumes before deleting it.</summary>
    [Fact]
    public async Task FailedPrerequisiteRetirementPreservesStageAndRetriesInOrder()
    {
        string? stage = null;
        var rejectRetirement = true;
        var cleanupError = new IOException("Writer is still using its output stage.");
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.True(File.Exists(stage));
            if (rejectRetirement)
            {
                throw cleanupError;
            }
            return ValueTask.CompletedTask;
        });
        var expected = new InvalidDataException("Writer failed before publication.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        try
        {
            var failure = Assert.Throws<InvalidDataException>(() => TransactionalOutputFile.WriteTransactionallyOwned(
                _outputPath, [_sourcePath], path =>
                {
                    stage = path;
                    File.WriteAllBytes(path, [7, 8, 9]);
                    throw expected;
                }, TestContext.Current.CancellationToken));
            Assert.Same(expected, failure);
            var retirement = Assert.IsType<MediaInputOwner>(failure.Data[StreamingMediaProcess.RetirementDataKey]);

            var retirementFailure = await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask());
            Assert.Same(cleanupError, retirementFailure);
            Assert.True(File.Exists(stage));
            Assert.Equal(1, prerequisite.Attempts);
            Assert.Equal(0, prerequisite.CompletedRetirements);
            rejectRetirement = false;
            await retirement.DisposeAsync();
            Assert.False(File.Exists(stage));
            Assert.Equal(2, prerequisite.Attempts);
            Assert.Equal(1, prerequisite.CompletedRetirements);
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(_outputPath,
                TestContext.Current.CancellationToken));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(_sourcePath,
                TestContext.Current.CancellationToken));
            await retirement.DisposeAsync();
            Assert.Equal(2, prerequisite.Attempts);
        }
        finally
        {
            rejectRetirement = false;
            if (expected.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable retained)
            {
                await retained.DisposeAsync();
            }
        }
    }

    /// <summary>An ordinary writer error retains its identity, cleans the stage and preserves protected and prior files.</summary>
    [Fact]
    public void OrdinaryWriterFailureCleansStageWithoutChangingDestination()
    {
        string? stage = null;
        var expected = new InvalidDataException("Writer rejected the source.");
        var failure = Assert.Throws<InvalidDataException>(() => TransactionalOutputFile.WriteTransactionallyOwned(
            _outputPath, [_sourcePath], path =>
            {
                stage = path;
                File.WriteAllBytes(path, [7, 8, 9]);
                throw expected;
            }, TestContext.Current.CancellationToken));

        Assert.Same(expected, failure);
        Assert.False(failure.Data.Contains(StreamingMediaProcess.RetirementDataKey));
        Assert.False(File.Exists(stage));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(_outputPath));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(_sourcePath));
    }

    /// <summary>Successful owning transactions install the written bytes while removing only their sibling stage.</summary>
    [Fact]
    public void SuccessfulTransactionInstallsOutputAndRemovesItsStage()
    {
        string? stage = null;
        TransactionalOutputFile.WriteTransactionallyOwned(_outputPath, [_sourcePath], path =>
        {
            stage = path;
            File.WriteAllBytes(path, [7, 8, 9]);
        }, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(stage));
        Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(_outputPath));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(_sourcePath));
        Assert.True(Directory.Exists(_directory));
    }

    /// <summary>A malformed writer directory remains outside file-only cleanup without changing its original error.</summary>
    [Fact]
    public void DirectoryAtStagePathPreservesOrdinaryFileOnlyCleanup()
    {
        string? stage = null;
        var expected = new InvalidDataException("Writer created a directory instead of an output file.");
        var failure = Assert.Throws<InvalidDataException>(() => TransactionalOutputFile.WriteTransactionallyOwned(
            _outputPath, [_sourcePath], path =>
            {
                stage = path;
                Directory.CreateDirectory(path);
                throw expected;
            }, TestContext.Current.CancellationToken));

        Assert.Same(expected, failure);
        Assert.False(failure.Data.Contains(StreamingMediaProcess.RetirementDataKey));
        Assert.True(Directory.Exists(stage));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(_outputPath));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(_sourcePath));
    }

    /// <summary>A Windows stage lock exposes the exact retryable cleanup owner without replacing the destination.</summary>
    [Fact]
    public async Task LockedWindowsStageRetainsItsCleanupOwnerUntilUnlocked()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows file-share deletion semantics.");
            return;
        }

        FileStream? held = null;
        TransactionalTemporaryFile? retirement = null;
        string? stage = null;
        var writerError = new InvalidDataException("Writer failed after creating its stage.");
        try
        {
            var failure = Assert.Throws<IOException>(() => TransactionalOutputFile.WriteTransactionallyOwned(
                _outputPath, [_sourcePath], path =>
                {
                    stage = path;
                    File.WriteAllBytes(path, [7, 8, 9]);
                    held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    throw writerError;
                }, TestContext.Current.CancellationToken));
            retirement = Assert.IsType<TransactionalTemporaryFile>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.NotSame(writerError, failure);
            Assert.True(File.Exists(stage));
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(_outputPath,
                TestContext.Current.CancellationToken));
            await held!.DisposeAsync();
            held = null;

            await retirement.DisposeAsync();
            Assert.False(File.Exists(stage));
            await retirement.DisposeAsync();
            Assert.True(Directory.Exists(_directory));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(_sourcePath,
                TestContext.Current.CancellationToken));
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
        }
    }
}

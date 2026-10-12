using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks staged Blender output and ordered retirement through the injected helper without launching Blender.</summary>
public sealed class BlendModelExporterRetirementTests : IDisposable
{
    private const string DirectoryPrefix = "blend-retirement-";
    private static readonly byte[] _previous = [1, 2, 3];
    private static readonly byte[] _prepared = [4, 5, 6, 7];
    private readonly string _outputRoot;
    private readonly string _directory;
    private readonly string _outputDirectory;
    private readonly string _outputPath;
    private readonly string _helperPath;
    private readonly ModelDocument _document = new() { Name = "synthetic", TriangleCount = 1 };

    /// <summary>Creates a tiny previous destination and dummy helper under one guarded repository output directory.</summary>
    /// <param name="paths">The existing repository fixture and output locations.</param>
    public BlendModelExporterRetirementTests(TestPaths paths)
    {
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.True(File.Exists(scriptPath), $"Expected copied Blender export script at {scriptPath}.");
        _outputRoot = paths.TestOutputDir ?? throw new DirectoryNotFoundException("Repository TestOutput is unavailable.");
        _directory = Path.Combine(_outputRoot, DirectoryPrefix + Guid.NewGuid().ToString("N"));
        _outputDirectory = Path.Combine(_directory, "output");
        Directory.CreateDirectory(_outputDirectory);
        _outputPath = Path.Combine(_outputDirectory, "synthetic.blend");
        _helperPath = Path.Combine(_directory, "dummy-blender");
        File.WriteAllBytes(_helperPath, [0]);
        File.WriteAllBytes(_outputPath, _previous);
    }

    /// <summary>Removes only this fixture's known directory after the existing cleanup helper validates its scope.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, DirectoryPrefix);

    /// <summary>Helper faults and own cancellation retain the exact stage until actual helper retirement precedes snapshots and source.</summary>
    /// <param name="cancel">Whether the helper throws the original own-token cancellation instead of an I/O failure.</param>
    /// <returns>Completion after explicit drainage and idempotent composite retirement.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedHelperFailureKeepsStageUntilHelperSnapshotsAndSourceRetire(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> order = [];
        string? stage = null;
        var helper = new BlendModelExporterRetirementTestOwner(async () =>
        {
            Assert.True(File.Exists(stage));
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(File.Exists(stage));
            order.Add("helper");
        });
        var snapshot = new AssetInputRetirementFixture("snapshot", order);
        var sourceLease = new AssetInputAsyncRetirementFixture("source", order);
        Exception expected = cancel
            ? new OperationCanceledException("Original helper cancellation.", cancellation.Token)
            : new IOException("Original helper failure.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = helper;
        expected.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        var exporter = new BlendModelExporter((_, _, document, path, token) =>
        {
            Assert.Same(_document, document);
            Assert.Equal(cancellation.Token, token);
            stage = path;
            File.WriteAllBytes(path, _prepared);
            if (cancel)
            {
                cancellation.Cancel(); // The injected helper remains a synchronous production seam.
            }
            throw expected;
        });
        MediaInputOwner? retained = null;
        try
        {
            var failure = Record.Exception(() => exporter.Export(_document, CreateRequest(cancellation.Token)));
            Assert.Same(expected, failure);
            if (cancel)
            {
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            AssertStagePath(stage);
            Assert.True(File.Exists(stage));
            Assert.Equal(_previous, await File.ReadAllBytesAsync(_outputPath, TestContext.Current.CancellationToken));
            var input = Assert.IsAssignableFrom<IAsyncDisposable>(DdxCompanionTextureCache.GetRetirement(expected));
            Assert.Same(input, DdxCompanionTextureCache.GetRetirement(expected));
            retained = new MediaInputOwner(input, sourceLease);
            var retiring = retained.DisposeAsync().AsTask();
            await helper.AttemptStarted.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
            Assert.True(File.Exists(stage));
            Assert.Equal(0, snapshot.Attempts);
            Assert.Equal(0, sourceLease.Attempts);
            release.TrySetResult();
            await retiring;
            await retained.DisposeAsync();
            Assert.Equal(["helper", "snapshot", "source"], order);
            Assert.Equal((1, 1), (helper.Attempts, helper.Completed));
            Assert.False(File.Exists(stage));
            Assert.Equal(_outputPath, Assert.Single(Directory.GetFiles(_outputDirectory)));
        }
        finally
        {
            release.TrySetResult();
            if (retained is not null)
            {
                await retained.DisposeAsync();
            }
            else if (expected.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable pending)
            {
                await pending.DisposeAsync();
            }
        }
    }

    /// <summary>A failed helper cleanup retains its stage and later inputs; explicit retry resumes before source release.</summary>
    /// <returns>Completion after one failed and one successful ordered retirement attempt.</returns>
    [Fact]
    public async Task FailedHelperRetirementRetriesBeforeDeletingStageAndReleasingSource()
    {
        List<string> order = [];
        string? stage = null;
        var rejectRetirement = true;
        var cleanup = new IOException("Helper still owns its staged output.");
        var helper = new BlendModelExporterRetirementTestOwner(() =>
        {
            Assert.True(File.Exists(stage));
            if (rejectRetirement)
            {
                throw cleanup;
            }
            order.Add("helper");
            return ValueTask.CompletedTask;
        });
        var snapshot = new AssetInputRetirementFixture("snapshot", order);
        var sourceLease = new AssetInputAsyncRetirementFixture("source", order);
        var expected = new InvalidDataException("Original helper failure before publication.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = helper;
        expected.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        var exporter = new BlendModelExporter((_, _, _, path, token) =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            stage = path;
            File.WriteAllBytes(path, _prepared);
            throw expected;
        });
        MediaInputOwner? retained = null;
        try
        {
            var failure = Assert.Throws<InvalidDataException>(() =>
                exporter.Export(_document, CreateRequest(TestContext.Current.CancellationToken)));
            Assert.Same(expected, failure);
            AssertStagePath(stage);
            var input = Assert.IsAssignableFrom<IAsyncDisposable>(DdxCompanionTextureCache.GetRetirement(failure));
            retained = new MediaInputOwner(input, sourceLease);

            Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => retained.DisposeAsync().AsTask()));
            Assert.True(File.Exists(stage));
            Assert.Equal((1, 0), (helper.Attempts, helper.Completed));
            Assert.Equal(0, snapshot.Attempts);
            Assert.Equal(0, sourceLease.Attempts);
            Assert.Equal(_previous, await File.ReadAllBytesAsync(_outputPath, TestContext.Current.CancellationToken));
            rejectRetirement = false;
            await retained.DisposeAsync();
            await retained.DisposeAsync();
            Assert.Equal(["helper", "snapshot", "source"], order);
            Assert.Equal((2, 1), (helper.Attempts, helper.Completed));
            Assert.False(File.Exists(stage));
        }
        finally
        {
            rejectRetirement = false;
            if (retained is not null)
            {
                await retained.DisposeAsync();
            }
            else if (expected.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable pending)
            {
                await pending.DisposeAsync();
            }
        }
    }

    /// <summary>An ordinary unmarked helper failure preserves its exception and cleans its incomplete file or directory.</summary>
    /// <param name="directoryStage">Whether the helper creates a directory at the stage path before failing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryHelperFailureCleansStageAndPreservesPreviousDestination(bool directoryStage)
    {
        var expected = new IOException("Original ordinary helper failure.");
        string? stage = null;
        var exporter = new BlendModelExporter((_, _, _, path, _) =>
        {
            stage = path;
            if (directoryStage)
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, "unexpected.bin"), [1]);
            }
            else
            {
                File.WriteAllBytes(path, _prepared);
            }
            throw expected;
        });

        var failure = Assert.Throws<IOException>(() =>
            exporter.Export(_document, CreateRequest(TestContext.Current.CancellationToken)));

        Assert.Same(expected, failure);
        AssertStagePath(stage);
        Assert.False(File.Exists(stage));
        Assert.False(Directory.Exists(stage));
        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Equal(_previous, File.ReadAllBytes(_outputPath));
        Assert.Equal(_outputPath, Assert.Single(Directory.GetFiles(_outputDirectory)));
    }

    /// <summary>Cancellation after a helper returns valid output is checked before replacing the previous destination.</summary>
    [Fact]
    public void LateCancellationPreservesPreviousDestinationAndCleansStage()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        string? stage = null;
        var exporter = new BlendModelExporter((_, _, _, path, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            stage = path;
            File.WriteAllBytes(path, _prepared);
            cancellation.Cancel(); // The injected helper returns synchronously with a completed file.
        });

        var failure = Assert.Throws<OperationCanceledException>(() =>
            exporter.Export(_document, CreateRequest(cancellation.Token)));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        AssertStagePath(stage);
        Assert.False(File.Exists(stage));
        Assert.Null(DdxCompanionTextureCache.GetRetirement(failure));
        Assert.Equal(_previous, File.ReadAllBytes(_outputPath));
        Assert.Equal(_outputPath, Assert.Single(Directory.GetFiles(_outputDirectory)));
    }

    /// <summary>A malformed helper-created directory retains the existing rejection and exact owned-directory cleanup.</summary>
    [Fact]
    public void HelperDirectoryOutputIsRejectedAndCleanedWithoutReplacingDestination()
    {
        string? stage = null;
        var exporter = new BlendModelExporter((_, _, _, path, _) =>
        {
            stage = path;
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, "unexpected.bin"), [1]);
        });

        var failure = Assert.Throws<InvalidOperationException>(() =>
            exporter.Export(_document, CreateRequest(TestContext.Current.CancellationToken)));

        Assert.Equal("Blender export helper completed successfully but did not produce a non-empty .blend file.",
            failure.Message);
        AssertStagePath(stage);
        Assert.False(Directory.Exists(stage));
        Assert.Equal(_previous, File.ReadAllBytes(_outputPath));
        Assert.Equal(_outputPath, Assert.Single(Directory.GetFileSystemEntries(_outputDirectory)));
    }

    /// <summary>Captures the existing output and dummy-helper options under the actual caller token.</summary>
    /// <param name="cancellationToken">The token forwarded unchanged to the injected helper and prepublication checks.</param>
    /// <returns>The normal Blender request without extra source or publication ownership.</returns>
    private MeshExportRequest CreateRequest(CancellationToken cancellationToken) => new()
    {
        OutputDirectory = _outputDirectory, OutputStem = "synthetic", Format = MeshOutputFormat.Blend,
        BlenderHelperPath = _helperPath, CancellationToken = cancellationToken
    };

    /// <summary>Checks the exact legacy generated sibling name before any ownership or cleanup assertions.</summary>
    /// <param name="stage">The path supplied by the real exporter to the injected helper.</param>
    private void AssertStagePath(string? stage)
    {
        var path = Assert.IsType<string>(stage);
        Assert.Equal(_outputDirectory, Path.GetDirectoryName(path));
        var leaf = Path.GetFileName(path);
        const string suffix = ".tmp.blend";
        Assert.StartsWith(".", leaf, StringComparison.Ordinal);
        Assert.EndsWith(suffix, leaf, StringComparison.Ordinal);
        Assert.True(Guid.TryParseExact(leaf[1..^suffix.Length], "N", out _));
    }
}

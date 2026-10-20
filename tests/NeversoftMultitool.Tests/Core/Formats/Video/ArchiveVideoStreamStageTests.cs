using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises actual streamed staging, byte integrity, original-name behavior and failure cleanup.</summary>
public sealed class ArchiveVideoStreamStageTests
{
    /// <summary>Nonseekable short reads are copied through bounded requests while preserving bytes, leaf names and caller input ownership.</summary>
    [Fact]
    public async Task ShortReadsAreBoundedAndInputRemainsOpen()
    {
        using var scope = new VideoStagingTestScope();
        var token = TestContext.Current.CancellationToken;
        var payload = Enumerable.Range(0, 131211).Select(value => checked((byte)(value % 251))).ToArray();
        using var source = new VideoStagingTestStream(payload, token);
        var stage = await ArchiveVideoTempFile.WriteAsync(scope.Name, "../language\\INTRO.bik.xen", source, token);
        var stageDirectory = Path.GetDirectoryName(stage.Path)!;
        try
        {
            Assert.Equal("INTRO.bik.xen", Path.GetFileName(stage.Path));
            Assert.Equal(payload, await File.ReadAllBytesAsync(stage.Path, token));
            Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.True(source.Reads > 2);
            Assert.False(source.IsDisposed);
            Assert.Equal(0, await source.ReadAsync(new byte[1], token));
        }
        finally
        {
            await stage.DisposeAsync();
        }
        Assert.False(Directory.Exists(stageDirectory));
        Assert.False(source.IsDisposed);
    }

    /// <summary>The streamed leaf preserves actual VID1 variant classification rather than only a matching string.</summary>
    /// <param name="name">The original game filename used by the existing parser.</param>
    /// <param name="variant">The established filename-specific decode profile.</param>
    [Theory]
    [InlineData("intro.vid", Vid1VideoVariant.ThawLongForm)]
    [InlineData("atvi.vid", Vid1VideoVariant.ThawAtvi)]
    public async Task StreamedOriginalLeafPreservesVid1Variant(string name, Vid1VideoVariant variant)
    {
        using var scope = new VideoStagingTestScope();
        var token = TestContext.Current.CancellationToken;
        using var source = new VideoStagingTestStream(Vid1VideoTestBuilder.CreateVideoVid1(), token);
        using var stage = await ArchiveVideoTempFile.WriteAsync(scope.Name, name, source, token);
        Assert.True(Vid1VideoFile.TryParse(stage.Path, out var file, out var error), error);
        Assert.NotNull(file);
        Assert.Equal(variant, file.Variant);
        Assert.False(source.IsDisposed);
    }

    /// <summary>Cancellation delivered after a real first read removes the partial stage and preserves the exact caller token.</summary>
    [Fact]
    public async Task CancellationDuringCopyRemovesStageAndLeavesInputOpen()
    {
        using var scope = new VideoStagingTestScope();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        string? stageDirectory = null;
        using var source = new VideoStagingTestStream(new byte[1024], canceled.Token, 17, async () =>
        {
            stageDirectory = Assert.Single(Directory.GetDirectories(scope.DirectoryPath));
            await canceled.CancelAsync();
        });
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ArchiveVideoTempFile.WriteAsync(scope.Name, "intro.pss", source, canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.NotNull(stageDirectory);
        Assert.False(Directory.Exists(stageDirectory));
        Assert.False(source.IsDisposed);
    }

    /// <summary>A later input failure preserves the original exception and removes a stage that already received bytes.</summary>
    [Fact]
    public async Task ReadFailureRemovesPartialStageWithoutClosingInput()
    {
        using var scope = new VideoStagingTestScope();
        var token = TestContext.Current.CancellationToken;
        var expected = new IOException("independent synthetic read failure");
        string? stageDirectory = null;
        using var source = new VideoStagingTestStream(new byte[1024], token, 17, () =>
        {
            stageDirectory = Assert.Single(Directory.GetDirectories(scope.DirectoryPath));
            return Task.CompletedTask;
        }, expected);
        var actual = await Assert.ThrowsAsync<IOException>(() =>
            ArchiveVideoTempFile.WriteAsync(scope.Name, "intro.str", source, token));
        Assert.Same(expected, actual);
        Assert.True(source.Reads > 1);
        Assert.NotNull(stageDirectory);
        Assert.False(Directory.Exists(stageDirectory));
        Assert.False(source.IsDisposed);
    }

    /// <summary>A pre-canceled request performs no stream reads or staging-directory creation.</summary>
    [Fact]
    public async Task PreCanceledStageDoesNotReadOrCreateOutput()
    {
        using var scope = new VideoStagingTestScope();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();
        using var source = new VideoStagingTestStream(new byte[] { 1, 2, 3 }, canceled.Token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ArchiveVideoTempFile.WriteAsync(scope.Name, "intro.vid", source, canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.False(Directory.Exists(scope.DirectoryPath));
        Assert.False(source.IsDisposed);
    }

    /// <summary>Shared staging consumes only the borrowed remainder and retains the complete decoder-significant leaf.</summary>
    [Fact]
    public async Task BorrowedRemainderKeepsFullCompoundLeaf()
    {
        using var scope = new VideoStagingTestScope();
        byte[] bytes = [0xA1, 0xB2, 0x10, 0x20, 0x30];
        using var input = new MemoryStream(bytes, writable: false) { Position = 2 };
        await using var stage = await ArchiveVideoTempFile.WriteAsync(scope.Name,
            "../movies\\Intro.Mixed.bik.xen", input, TestContext.Current.CancellationToken);

        Assert.Equal("Intro.Mixed.bik.xen", Path.GetFileName(stage.Path));
        Assert.Equal(bytes[2..], await File.ReadAllBytesAsync(stage.Path, TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, input.Position);
        Assert.True(input.CanRead);
    }

    /// <summary>Exact-file retirement preserves an unexpected child and keeps the stage owner retryable.</summary>
    /// <param name="synchronous">Whether to exercise the existing best-effort synchronous disposal facade.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedStageChildSurvivesFailedRetirement(bool synchronous)
    {
        using var scope = new VideoStagingTestScope();
        using var input = new MemoryStream(new byte[] { 1, 2, 3 }, writable: false);
        var stage = await ArchiveVideoTempFile.WriteAsync(scope.Name, "intro.vid", input,
            TestContext.Current.CancellationToken);
        var directory = Path.GetDirectoryName(stage.Path)!;
        var unexpected = Path.Combine(directory, "caller-marker.txt");
        await File.WriteAllTextAsync(unexpected, "Keep this independent child.", TestContext.Current.CancellationToken);
        try
        {
            if (synchronous)
            {
#pragma warning disable S6966 // This case deliberately exercises the public synchronous best-effort disposal facade.
                stage.Dispose();
#pragma warning restore S6966
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => stage.DisposeAsync().AsTask());
            }
            Assert.True(Directory.Exists(directory));
            Assert.Equal("Keep this independent child.",
                await File.ReadAllTextAsync(unexpected, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(stage.Path));
            Assert.True(input.CanRead);

            File.Delete(unexpected);
            await stage.DisposeAsync();
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (File.Exists(unexpected))
            {
                File.Delete(unexpected);
            }
            await stage.DisposeAsync();
        }
    }

    /// <summary>A failed Shared copy retains exact staged bytes behind upstream cleanup without closing its borrowed cursor.</summary>
    [Fact]
    public async Task MarkedReadFailureRetainsStageUntilExplicitRetry()
    {
        using var scope = new VideoStagingTestScope();
        var token = TestContext.Current.CancellationToken;
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("upstream", order, failures: 1);
        var expected = new IOException("Archive input failed after its first chunk.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(new ExploreArchiveOwner(prerequisite));
        string? directory = null;
        using var input = new VideoStagingTestStream(new byte[1024], token, 17, () =>
        {
            directory = Assert.Single(Directory.GetDirectories(scope.DirectoryPath));
            return Task.CompletedTask;
        }, expected);
        try
        {
            var actual = await Assert.ThrowsAsync<IOException>(() =>
                ArchiveVideoTempFile.WriteAsync(scope.Name, "../movies\\atvi.VID", input, token));
            Assert.Same(expected, actual);
            Assert.NotNull(directory);
            var path = Path.Combine(directory, "atvi.VID");
            Assert.Equal(path, actual.Data[MediaProcessInputFile.PreparedInputPathDataKey]);
            Assert.True(File.Exists(path));
            Assert.False(input.IsDisposed);
            Assert.Equal(0, prerequisite.Attempts);

            var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(VideoConversionOperation.GetRetirement(actual));
            Assert.Same(prerequisite.Failure,
                await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask()));
            Assert.True(File.Exists(path));
            Assert.False(input.IsDisposed);

            await retirement.DisposeAsync();
            await retirement.DisposeAsync();
            Assert.False(Directory.Exists(directory));
            Assert.False(input.IsDisposed);
            Assert.Equal(2, prerequisite.Attempts);
            Assert.Equal(1, prerequisite.SuccessfulDisposals);
            Assert.Equal(2, order.Count);
            Assert.Equal("upstream", order[0]);
            Assert.Equal("upstream", order[1]);
        }
        finally
        {
            if (expected.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable retained)
            {
                try
                {
                    await retained.DisposeAsync();
                }
                catch (IOException)
                {
                    await retained.DisposeAsync();
                }
            }
        }
    }
}

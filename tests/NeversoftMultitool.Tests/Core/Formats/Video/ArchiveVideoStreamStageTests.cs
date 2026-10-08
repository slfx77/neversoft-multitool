using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;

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
}

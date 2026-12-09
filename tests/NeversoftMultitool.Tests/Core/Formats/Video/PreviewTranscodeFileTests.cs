// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>
///     N3c follow-up (d): a video preview's transcode is one private file per preview, deleted with its owner and
///     never reused; nothing is kept on disk between selections or sessions, and what earlier runs left is removed.
/// </summary>
public sealed class PreviewTranscodeFileTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nmt-preview-");

    /// <summary>The transcode lives in its own transcode-&lt;process&gt;-* folder, which disposal removes.</summary>
    [Fact]
    public async Task TheTranscodeLivesInItsOwnFolderUntilDisposed()
    {
        var token = TestContext.Current.CancellationToken;
        var transcode = await PreviewTranscodeFile.CreateAsync(WritesMp4, "intro.sfd", _root.FullName, token);
        Assert.NotNull(transcode);
        var folder = Path.GetFileName(transcode.Folder);
        var prefix = PreviewTranscodeFile.FolderPrefix +
                     Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-";
        Assert.StartsWith(prefix, folder, StringComparison.Ordinal);
        Assert.Equal(_root.FullName, Path.GetDirectoryName(transcode.Folder));
        Assert.True(File.Exists(transcode.Path));
        Assert.Equal(transcode.Folder, Path.GetDirectoryName(transcode.Path));
        await transcode.DisposeAsync();
        Assert.False(Directory.Exists(transcode.Folder));
        await transcode.DisposeAsync();
    }

    /// <summary>Two previews of one file never share a path: nothing is reused.</summary>
    [Fact]
    public async Task TwoTranscodesNeverShareAPath()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = await PreviewTranscodeFile.CreateAsync(WritesMp4, "intro.sfd", _root.FullName, token);
        await using var second = await PreviewTranscodeFile.CreateAsync(WritesMp4, "intro.sfd", _root.FullName, token);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.Folder, second.Folder);
        Assert.NotEqual(first.Path, second.Path);
    }

    /// <summary>No output gives null, a failed or cancelled conversion throws; none leaves a folder.</summary>
    [Fact]
    public async Task AFailedCancelledOrEmptyConversionLeavesNoFolder()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Null(await PreviewTranscodeFile.CreateAsync(static (_, folder, _) =>
            new SfdConvertResult { Success = false, ErrorMessage = "no video" }, "intro.sfd", _root.FullName, token));
        Assert.Null(await PreviewTranscodeFile.CreateAsync(static (_, folder, _) =>
            new SfdConvertResult { Success = true, OutputPath = Path.Combine(folder, "missing.mp4") }, "intro.sfd",
            _root.FullName, token));
        await Assert.ThrowsAsync<IOException>(() => PreviewTranscodeFile.CreateAsync(static (_, folder, _) =>
        {
            File.WriteAllBytes(Path.Combine(folder, "partial.mp4"), [1]);
            throw new IOException("ffmpeg stopped");
        }, "intro.sfd", _root.FullName, token));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PreviewTranscodeFile.CreateAsync(
            (path, folder, _) =>
            {
                var result = WritesMp4(path, folder, CancellationToken.None);
                cancellation.Cancel();
                return result;
            }, "intro.sfd", _root.FullName, cancellation.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root.FullName));
    }

    /// <summary>
    ///     The start-up sweep removes the retired 30-day cache and the folders of processes that no longer run; the
    ///     folders of running processes, this one included, and any other folder stay.
    /// </summary>
    [Fact]
    public void TheSweepRemovesTheRetiredCacheAndDeadProcessFolders()
    {
        var live = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        string[] kept = ["transcode-" + live + "-a", "transcode-7-b", "stage-1", "transcode-x"];
        string[] removed = ["cache", "transcode-9-c"];
        foreach (var name in kept.Concat(removed))
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root.FullName, name));
            File.WriteAllBytes(Path.Combine(folder.FullName, "old.mp4"), [1, 2]);
        }

        PreviewTranscodeFile.SweepStale(_root.FullName, static id => id == 7);
        Assert.Equal(kept.Order(StringComparer.Ordinal),
            Directory.EnumerateDirectories(_root.FullName).Select(static path => Path.GetFileName(path))
                .Order(StringComparer.Ordinal));
        PreviewTranscodeFile.SweepStale(Path.Combine(_root.FullName, "absent"), static _ => false);
    }

    /// <summary>Removes the test's folder.</summary>
    public void Dispose()
    {
        _root.Delete(recursive: true);
    }

    /// <summary>A converter that writes a small MP4 named after the input into the folder.</summary>
    /// <param name="path">The input path.</param>
    /// <param name="folder">The output folder.</param>
    /// <param name="token">Unused.</param>
    /// <returns>A successful result.</returns>
    private static SfdConvertResult WritesMp4(string path, string folder, CancellationToken token)
    {
        var output = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".mp4");
        File.WriteAllBytes(output, [0, 0, 0, 24]);
        return new SfdConvertResult { Success = true, OutputPath = output };
    }
}

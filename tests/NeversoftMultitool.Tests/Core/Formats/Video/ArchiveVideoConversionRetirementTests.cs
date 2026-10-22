// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.BinaryIO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks filename-preserving archive-video stage cleanup stays ahead of the original cursor and source lease.</summary>
public sealed class ArchiveVideoConversionRetirementTests
{
    private static readonly byte[] InputBytes = [0x31, 0x72, 0xA9, 0x04];
    private static readonly byte[] OutputBytes = [0x62, 0x99, 0x03];
    private const string EntryName = "folder/original.PSS";

    /// <summary>A returned converter result survives failed stage cleanup while the original cursor remains retained.</summary>
    /// <param name="success">Whether the existing converter reports success or an ordinary conversion failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageCleanupFailureRetainsNormalResultAndCursor(bool success)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(InputBytes);
        using var source = new EncodedVideoTestSource(cursor, EntryName);
        var output = Path.Combine(directory.Path, "chosen.mp4");
        var result = new SfdConvertResult
        {
            Success = success,
            ErrorMessage = success ? null : "Original ordinary conversion failure.",
            OutputPath = success ? output : null,
            BlackFramesSubstituted = 2
        };
        string? stagePath = null;
        string? sentinel = null;
        Exception? observed = null;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var failure = Assert.Throws<IOException>(() => VideoConversionOperation.ConvertFromSource(source,
                EntryName, directory.Path, null, "chosen", (path, destination, progress, stem, forwardedToken) =>
                {
                    stagePath = path;
                    Assert.Equal("original.PSS", Path.GetFileName(path));
                    Assert.Equal(directory.Path, destination);
                    Assert.Null(progress);
                    Assert.Equal("chosen", stem);
                    Assert.Equal(token, forwardedToken);
                    Assert.Equal(InputBytes, File.ReadAllBytes(path));
                    Assert.Equal(0, cursor.DisposalAttempts);
                    sentinel = AddForeignFile(path);
                    File.WriteAllBytes(output, OutputBytes);
                    return result;
                }, token));
            observed = failure;

            Assert.Same(result, failure.Data[VideoConversionOperation.ConversionResultDataKey]);
            Assert.Equal(stagePath, failure.Data[VideoConversionOperation.PreparedInputPathDataKey]);
            Assert.NotNull(stagePath);
            Assert.NotNull(sentinel);
            Assert.False(File.Exists(stagePath));
            Assert.True(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.True(File.Exists(sentinel));
            Assert.Equal(OutputBytes, await File.ReadAllBytesAsync(output, token));
            Assert.Equal(0, cursor.DisposalAttempts);
            Assert.True(cursor.CanRead);
            AssertSourceBorrowed(source, cursor, token);
            var owner = VideoConversionOperation.GetRetirement(failure);
            Assert.NotNull(owner);
            Assert.Same(owner, VideoConversionOperation.GetRetirement(failure));

            await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

            Assert.Equal(0, cursor.DisposalAttempts);
            File.Delete(sentinel);
            await owner.DisposeAsync();
            Assert.False(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.False(cursor.CanRead);
            Assert.Equal(1, cursor.DisposalAttempts);
            await owner.DisposeAsync();
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.Equal(OutputBytes, await File.ReadAllBytesAsync(output, token));
            AssertSourceBorrowed(source, cursor, token);
        }
        finally
        {
            await RetireFinallyAsync(observed, sentinel, stagePath);
        }
    }

    /// <summary>Original converter errors and caller cancellation retain their identity ahead of independent cleanup failure.</summary>
    /// <param name="cancel">Whether the original converter throws cancellation with the exact caller token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThrownFailureRemainsPrimaryWhileStageBlocksCursor(bool cancel)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new EncodedVideoTestCursor(InputBytes);
        using var source = new EncodedVideoTestSource(cursor, EntryName);
        Exception expected = cancel
            ? new OperationCanceledException("Original converter cancellation.", cancellation.Token)
            : new IOException("Original converter failure.");
        string? stagePath = null;
        string? sentinel = null;
        try
        {
            var actual = Assert.ThrowsAny<Exception>(() => VideoConversionOperation.ConvertFromSource(source,
                EntryName, directory.Path, null, null, (path, _, _, _, forwardedToken) =>
                {
                    stagePath = path;
                    Assert.Equal(cancellation.Token, forwardedToken);
                    sentinel = AddForeignFile(path);
                    if (cancel)
                    {
                        cancellation.Cancel();
                    }
                    throw expected;
                }, cancellation.Token));

            Assert.Same(expected, actual);
            if (actual is OperationCanceledException canceled)
            {
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
            }
            Assert.IsAssignableFrom<IOException>(actual.Data["MediaProcessInputFile.CleanupFailure"]);
            Assert.False(actual.Data.Contains(VideoConversionOperation.ConversionResultDataKey));
            Assert.Equal(stagePath, actual.Data[VideoConversionOperation.PreparedInputPathDataKey]);
            Assert.Equal(0, cursor.DisposalAttempts);
            Assert.True(cursor.CanRead);
            AssertSourceBorrowed(source, cursor, cancellation.Token);
            var owner = VideoConversionOperation.GetRetirement(actual);
            Assert.NotNull(owner);
            Assert.NotNull(sentinel);
            File.Delete(sentinel);

            await owner.DisposeAsync();

            Assert.False(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.False(cursor.CanRead);
            await owner.DisposeAsync();
            Assert.Equal(1, cursor.DisposalAttempts);
            AssertSourceBorrowed(source, cursor, cancellation.Token);
        }
        finally
        {
            await RetireFinallyAsync(expected, sentinel, stagePath);
        }
    }

    /// <summary>Existing input and process prerequisites drain once in order before the private stage and original cursor.</summary>
    /// <param name="markers">Input only, distinct process/input owners, or the same owner under both existing keys.</param>
    [Theory]
    [InlineData("input")]
    [InlineData("distinct")]
    [InlineData("same")]
    public async Task ExistingPrerequisitesPrecedeStageAndCursorWithoutDuplicateRetirement(string markers)
    {
        using var directory = new VideoConversionTestDirectory();
        using var cursor = new EncodedVideoTestCursor(InputBytes);
        using var source = new EncodedVideoTestSource(cursor, EntryName);
        var expected = new IOException("Original prerequisite failure.");
        string? stagePath = null;
        string? sentinel = null;
        var order = new List<string>();
        TransactionalOutputRetirementTestOwner? process = null;
        var input = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.True(File.Exists(stagePath));
            Assert.Equal(0, cursor.DisposalAttempts);
            if (markers == "distinct")
            {
                Assert.Equal(1, process!.CompletedRetirements);
            }
            order.Add(markers == "same" ? "shared" : "input");
            return ValueTask.CompletedTask;
        });
        expected.Data[VideoConversionOperation.InputRetirementDataKey] = input;
        if (markers == "distinct")
        {
            process = new TransactionalOutputRetirementTestOwner(() =>
            {
                Assert.True(File.Exists(stagePath));
                Assert.Equal(0, input.Attempts);
                Assert.Equal(0, cursor.DisposalAttempts);
                order.Add("process");
                return ValueTask.CompletedTask;
            });
            expected.Data[StreamingMediaProcess.RetirementDataKey] = process;
        }
        else if (markers == "same")
        {
            expected.Data[StreamingMediaProcess.RetirementDataKey] = input;
        }
        var token = TestContext.Current.CancellationToken;
        try
        {
            var actual = Assert.Throws<IOException>(() => VideoConversionOperation.ConvertFromSource(source,
                EntryName, directory.Path, null, null, (path, _, _, _, forwardedToken) =>
                {
                    stagePath = path;
                    Assert.Equal(token, forwardedToken);
                    sentinel = AddForeignFile(path);
                    throw expected;
                }, token));

            Assert.Same(expected, actual);
            Assert.Equal(0, input.Attempts);
            Assert.Equal(0, process?.Attempts ?? 0);
            Assert.Empty(order);
            Assert.True(File.Exists(stagePath));
            Assert.Equal(0, cursor.DisposalAttempts);
            var owner = VideoConversionOperation.GetRetirement(actual);
            Assert.NotNull(owner);
            Assert.Same(owner, VideoConversionOperation.GetRetirement(actual));

            await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

            string[] expectedOrder = markers switch
            {
                "distinct" => ["process", "input"],
                "same" => ["shared"],
                _ => ["input"]
            };
            Assert.Equal(expectedOrder, order);
            Assert.Equal(1, input.Attempts);
            Assert.Equal(1, input.CompletedRetirements);
            if (process is not null)
            {
                Assert.Equal(1, process.Attempts);
                Assert.Equal(1, process.CompletedRetirements);
            }
            Assert.False(File.Exists(stagePath));
            Assert.True(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.Equal(0, cursor.DisposalAttempts);

            await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());

            Assert.Equal(1, input.Attempts);
            Assert.Equal(0, cursor.DisposalAttempts);
            Assert.NotNull(sentinel);
            File.Delete(sentinel);
            await owner.DisposeAsync();
            Assert.False(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.False(cursor.CanRead);
            await owner.DisposeAsync();
            Assert.Equal(1, input.Attempts);
            Assert.Equal(1, process?.Attempts ?? 1);
            Assert.Equal(1, cursor.DisposalAttempts);
            AssertSourceBorrowed(source, cursor, token);
        }
        finally
        {
            await RetireFinallyAsync(expected, sentinel, stagePath);
        }
    }

    /// <summary>A failed original cursor close retains the result after stage retirement and retries that cursor once.</summary>
    [Fact]
    public async Task OriginalCursorCloseFailureRetainsResultAndRetriesAfterStage()
    {
        using var directory = new VideoConversionTestDirectory();
        var expected = new IOException("Original cursor close failed once.");
        using var cursor = new EncodedVideoTestCursor(InputBytes) { FirstCleanupFailure = expected };
        using var source = new EncodedVideoTestSource(cursor, EntryName);
        var result = new SfdConvertResult { Success = true, BlackFramesSubstituted = 3 };
        string? stagePath = null;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var actual = Assert.Throws<IOException>(() => VideoConversionOperation.ConvertFromSource(source,
                EntryName, directory.Path, null, null, (path, _, _, _, _) =>
                {
                    stagePath = path;
                    Assert.True(File.Exists(path));
                    Assert.Equal(0, cursor.DisposalAttempts);
                    return result;
                }, token));

            Assert.Same(expected, actual);
            Assert.Same(result, actual.Data[VideoConversionOperation.ConversionResultDataKey]);
            Assert.Equal(stagePath, actual.Data[VideoConversionOperation.PreparedInputPathDataKey]);
            Assert.False(File.Exists(stagePath));
            Assert.False(Directory.Exists(Path.GetDirectoryName(stagePath)));
            Assert.Equal(1, cursor.DisposalAttempts);
            Assert.True(cursor.CanRead);
            var owner = VideoConversionOperation.GetRetirement(actual);
            Assert.NotNull(owner);

            await owner.DisposeAsync();

            Assert.False(cursor.CanRead);
            Assert.Equal(2, cursor.DisposalAttempts);
            await owner.DisposeAsync();
            Assert.Equal(2, cursor.DisposalAttempts);
            AssertSourceBorrowed(source, cursor, token);
        }
        finally
        {
            await RetireFinallyAsync(expected, null, stagePath);
        }
    }

    /// <summary>Adds only a test-owned foreign file so exact-file cleanup cannot delete the still-nonempty directory.</summary>
    /// <param name="stagePath">The actual filename-preserving private input returned to the converter seam.</param>
    /// <returns>The precise small sentinel which this test must remove before retrying stage retirement.</returns>
    private static string AddForeignFile(string stagePath)
    {
        var sentinel = Path.Combine(Path.GetDirectoryName(stagePath)!, "fixture-foreign-owner.txt");
        using var output = new FileStream(sentinel, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(OutputBytes);
        return sentinel;
    }

    /// <summary>Checks original source ownership and bounded forward-copy behavior independently of cursor retirement.</summary>
    /// <param name="source">The exact borrowed archive source.</param>
    /// <param name="cursor">The separately acquired original cursor.</param>
    /// <param name="token">The original caller token used for acquisition.</param>
    private static void AssertSourceBorrowed(EncodedVideoTestSource source, EncodedVideoTestCursor cursor,
        CancellationToken token)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(token, source.OpenToken);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(0, source.Disposals);
        Assert.Equal(InputBytes.Length, cursor.BytesRead);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
    }

    /// <summary>Removes only the fixture sentinel and retires the same published owner if an assertion interrupts normal retry.</summary>
    /// <param name="failure">The already completed conversion/cleanup failure carrying the existing retirement marker.</param>
    /// <param name="sentinel">The exact foreign file created by this fixture, if any.</param>
    /// <param name="stagePath">The private stage returned to this synchronous fixture's converter seam, if any.</param>
    /// <remarks>The optional second attempt is bounded to the fixture's one configured first cursor-close failure.
    /// A missing marker can occur only when an implementation under test incorrectly returned or lost ownership;
    /// the fallback then removes only this completed fixture's exact private file and empty directory.</remarks>
    private static async Task RetireFinallyAsync(Exception? failure, string? sentinel, string? stagePath)
    {
        if (sentinel is not null && File.Exists(sentinel))
        {
            File.Delete(sentinel);
        }
        var owner = failure is null ? null : VideoConversionOperation.GetRetirement(failure);
        if (owner is not null)
        {
            try
            {
                await owner.DisposeAsync();
            }
            catch (IOException)
            {
                await owner.DisposeAsync();
            }
            return;
        }
        if (stagePath is not null)
        {
            File.Delete(stagePath);
            var directory = Path.GetDirectoryName(stagePath)!;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: false);
            }
        }
    }
}

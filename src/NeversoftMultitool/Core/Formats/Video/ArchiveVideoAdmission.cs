using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Classifies archive video names and overloaded headers without requesting an encoded payload array.</summary>
internal static class ArchiveVideoAdmission
{
    private const string InputRetirementKey = "NeversoftMultitool.VideoAdmission.InputRetirement";
    private const string CleanupFailureKey = "NeversoftMultitool.VideoAdmission.CleanupFailure";

    /// <summary>Owns a temporary cursor while applying the archive browser's existing format gates.</summary>
    /// <param name="source">The original occurrence, whose source owner or BrowserLease remains with the caller.</param>
    /// <param name="cancellationToken">Cancels opening, header reads and any bounded snapshot copy.</param>
    /// <returns>Whether the original suffix and, for TGR/SMO, content satisfy the existing admission rules.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled; failed cleanup remains available through <see cref="GetRetirement"/>.</exception>
    /// <remarks>
    /// Other suffixes remain name-only and never open the source. TGR reads four bytes; seekable SMO reads
    /// 60 bytes and its actual length. Forward-only or unknown-length SMO uses Shared's bounded-memory
    /// snapshot, limited to Int32.MaxValue temporary bytes. Legacy OpenRead adapters may themselves buffer.
    /// Ordinary open/read failures decline after cleanup succeeds. Cleanup failures propagate with ordered,
    /// retryable ownership; the caller must retain that owner before releasing its source lease.
    /// </remarks>
    public static async ValueTask<bool> IsVideoAsync(AssetSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var isTgr = OrdinalFileName.HasExtension(source.EntryName, ".tgr");
        var isSmo = OrdinalFileName.HasExtension(source.EntryName, ".smo");
        if (!isTgr && !isSmo)
        {
            return FfmpegVideoFormats.HasVideoSuffix(source.EntryName)
                   || OrdinalFileName.HasExtension(source.EntryName, ".vid")
                   || OrdinalFileName.HasExtension(source.EntryName, ".str");
        }

        var resources = new List<IAsyncDisposable>();
        Exception? failure = null;
        var admitted = false;
        try
        {
            var input = source.OpenRead(cancellationToken);
            resources.Add(new ExploreArchiveOwner(input));
            cancellationToken.ThrowIfCancellationRequested();
            if (input.CanSeek)
            {
                input.Position = 0;
            }

            if (isTgr)
            {
                var header = new byte[4];
                admitted = await ReadHeaderAsync(input, header, cancellationToken).ConfigureAwait(false) == header.Length
                           && FfmpegVideoFormats.IsBink(header);
            }
            else
            {
                var length = TryGetLength(input);
                if (length is null)
                {
                    var snapshot = SeekableInputSnapshot.Create(input, int.MaxValue, cancellationToken);
                    resources.Insert(0, new ExploreArchiveOwner(snapshot));
                    input = snapshot.Stream;
                    length = snapshot.Length;
                }

                var header = new byte[60];
                admitted = await ReadHeaderAsync(input, header, cancellationToken).ConfigureAwait(false) == header.Length
                           && FfmpegVideoFormats.IsThps4PcSmo(header, length.Value)
                           && input.Length == length.Value;
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = error;
            var failedSnapshot = AssetInputRetirement.GetRetirement(error,
                "NeversoftMultitool.VideoAdmission.PreparationRetirement",
                [["SeekableInputSnapshot.InputRetirement"]], []);
            if (failedSnapshot is not null)
            {
                resources.Insert(0, failedSnapshot);
            }
        }

        var retirement = new MediaInputOwner([.. resources]);
        try
        {
            await retirement.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            failure ??= cleanupFailure;
            failure.Data[CleanupFailureKey] = cleanupFailure;
            failure.Data[InputRetirementKey] = retirement;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            if (failure is OperationCanceledException canceled && canceled.CancellationToken == cancellationToken)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            var cancellation = new OperationCanceledException("Archive video discovery was canceled.", failure,
                cancellationToken);
            if (failure?.Data[InputRetirementKey] is IAsyncDisposable owner)
            {
                cancellation.Data[InputRetirementKey] = owner;
            }
            throw cancellation;
        }

        if (failure?.Data[InputRetirementKey] is IAsyncDisposable)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return failure is null && admitted;
    }

    /// <summary>Projects retained scan prerequisites through the existing ordered input-retirement implementation.</summary>
    /// <param name="error">The completed admission failure, including cleanup markers.</param>
    /// <returns>A cached retryable owner, or null when all cursors and snapshots were retired.</returns>
    internal static IAsyncDisposable? GetRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, "NeversoftMultitool.VideoAdmission.ProjectedRetirement",
            [[InputRetirementKey]], []);

    /// <summary>Reads only the required header, tolerating partial reads and checking cancellation after each one.</summary>
    /// <param name="input">The privately opened cursor, positioned at the start of its content.</param>
    /// <param name="header">The bounded four- or sixty-byte destination.</param>
    /// <param name="cancellationToken">The original scan token.</param>
    /// <returns>The bytes read, which may be shorter than the header on EOF.</returns>
    private static async ValueTask<int> ReadHeaderAsync(Stream input, byte[] header,
        CancellationToken cancellationToken)
    {
        var count = 0;
        while (count < header.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await input.ReadAsync(header.AsMemory(count), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                break;
            }
            count += read;
        }
        return count;
    }

    /// <summary>Uses a seekable cursor's actual length, choosing bounded snapshot preparation when it is unavailable.</summary>
    /// <param name="input">The privately owned source cursor.</param>
    /// <returns>The nonnegative length, or null for a forward-only or unknown-length stream.</returns>
    private static long? TryGetLength(Stream input)
    {
        if (!input.CanSeek)
        {
            return null;
        }
        try
        {
            var length = input.Length;
            return length >= 0 ? length : null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}

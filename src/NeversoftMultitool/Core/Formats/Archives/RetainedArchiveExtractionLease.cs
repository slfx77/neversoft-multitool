using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>One captured archive job's Shared lease, serialized with other jobs and its own retirement.</summary>
internal sealed class RetainedArchiveExtractionLease : IAsyncDisposable
{
    private readonly RetainedArchiveInput _input;
    private readonly MediaInputLease _lease;
    private bool _closing;

    /// <summary>Takes an already acquired Shared child before the caller queues any extraction.</summary>
    /// <param name="input">The retained original cursor and naming path.</param>
    /// <param name="lease">The independent Shared input reference owned by this job.</param>
    internal RetainedArchiveExtractionLease(RetainedArchiveInput input, MediaInputLease lease)
    {
        _input = input;
        _lease = lease;
    }

    /// <summary>The source naming path captured with this job.</summary>
    internal string InputPath => _input.InputPath;

    /// <summary>The original reader identity captured with this job.</summary>
    internal ArchiveExtractionFormat Format => _input.Format;

    /// <summary>Extracts with exclusive cursor access held through every original progress callback.</summary>
    /// <param name="outputDirectory">Existing caller-selected destination.</param>
    /// <param name="progress">Original completed-entry callback, executed before releasing cursor ownership.</param>
    /// <param name="token">Original entry-boundary cancellation token, including waiting for cursor access.</param>
    internal void Extract(string outputDirectory, Action<int, int>? progress, CancellationToken token)
    {
        ThrowIfClosing();
        _input.Extract(this, outputDirectory, progress, token);
    }

    /// <summary>Rejects new cursor work once retirement has begun, including queued work not yet admitted.</summary>
    internal void ThrowIfClosing() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);

    /// <summary>Drains active extraction and callbacks; the caller retains this exact handle after a failed release.</summary>
    /// <returns>The child's retirement attempt, retryable through this same reference.</returns>
    public ValueTask DisposeAsync()
    {
        Volatile.Write(ref _closing, true);
        return _input.ReleaseLeaseAsync(_lease);
    }
}

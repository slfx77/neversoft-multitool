using System.Runtime.ExceptionServices;

namespace NeversoftMultitool;

/// <summary>Retains an archive's processed prefix independently of queued presentation callbacks.</summary>
/// <remarks>
/// Processed entries retain the extractor's existing meaning, including entries intentionally skipped by a format.
/// Recording may run on a worker; live and terminal presentation must run serially on the presentation thread.
/// The caller continues to enforce source and job identity before publishing any row or percentage.
/// </remarks>
internal sealed class ArchiveExtractionProgress
{
    private readonly object _gate = new();
    private readonly int _listedEntryCount;
    private int _processedCount;
    private int _totalCount;
    private int _presentedCount;
    private bool _hasProgress;
    private bool _isTerminal;

    /// <summary>Captures the immutable listing size without acquiring or replacing any source ownership.</summary>
    /// <param name="listedEntryCount">The number of original rows whose terminal states will be reconciled.</param>
    /// <exception cref="ArgumentOutOfRangeException">The listing count is negative.</exception>
    internal ArchiveExtractionProgress(int listedEntryCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(listedEntryCount);
        _listedEntryCount = listedEntryCount;
    }

    /// <summary>Records the processed high-water mark before reporting or dispatching can fail.</summary>
    /// <param name="current">The format's count of processed entries, rather than a count of emitted files.</param>
    /// <param name="total">The format's reported total, used for the existing percentage presentation.</param>
    internal void RecordProcessed(int current, int total)
    {
        lock (_gate)
        {
            if (_isTerminal || current < _processedCount)
            {
                return;
            }
            _processedCount = current;
            _totalCount = total;
            _hasProgress = true;
        }
    }

    /// <summary>Captures bounded processed occurrences and the original percentage under the existing progress lock.</summary>
    /// <param name="succeeded">Uses the original listing and 100 percent only after extraction returned normally.</param>
    /// <returns>Processed occurrences including skips, and the historical percentage from the format's reported total.</returns>
    /// <remarks>This is presentation data only; it neither proves written outputs nor changes row or worker ownership.</remarks>
    internal (int ConfirmedCount, double Percentage) CapturePresentation(bool succeeded = false)
    {
        lock (_gate)
        {
            if (succeeded)
            {
                return (_listedEntryCount, 100);
            }
            return (Math.Clamp(_processedCount, 0, _listedEntryCount), Percentage(_processedCount, _totalCount));
        }
    }

    /// <summary>Publishes the latest processed prefix once, ignoring obsolete callbacks after terminal reconciliation.</summary>
    /// <param name="setStatus">Sets one captured row's state on the presentation thread.</param>
    /// <param name="setProgress">Sets the percentage on the presentation thread.</param>
    internal void ApplyLive(Action<int, ExtractionStatus> setStatus, Action<double> setProgress)
    {
        int processed;
        int total;
        lock (_gate)
        {
            if (_isTerminal || !_hasProgress)
            {
                return;
            }
            processed = _processedCount;
            total = _totalCount;
        }
        var confirmed = Math.Min(processed, _listedEntryCount);
        while (_presentedCount < confirmed)
        {
            setStatus(_presentedCount, ExtractionStatus.Done);
            ++_presentedCount;
        }
        if (processed < _listedEntryCount)
        {
            setStatus(processed, ExtractionStatus.Processing);
        }
        setProgress(Percentage(processed, total));
    }

    /// <summary>Closes live publication and reconciles every original row before any awaited resource retirement.</summary>
    /// <param name="succeeded">True only when extraction returned normally; preserves callback-free successful routes.</param>
    /// <param name="setStatus">Sets completed-prefix rows to Done and interrupted remaining rows to Pending.</param>
    /// <param name="setProgress">Publishes 100 percent on success, or the last recorded percentage on interruption.</param>
    /// <remarks>All terminal notifications are attempted before an observer failure is rethrown.</remarks>
    /// <exception cref="AggregateException">Multiple terminal observers fail; every original failure is retained.</exception>
    internal void Complete(bool succeeded, Action<int, ExtractionStatus> setStatus, Action<double> setProgress)
    {
        int processed;
        int total;
        lock (_gate)
        {
            _isTerminal = true;
            processed = succeeded ? _listedEntryCount : _processedCount;
            total = _totalCount;
        }
        List<Exception>? failures = null;
        for (var index = 0; index < _listedEntryCount; ++index)
        {
            try
            {
                setStatus(index, index < processed ? ExtractionStatus.Done : ExtractionStatus.Pending);
            }
            catch (Exception error)
            {
                (failures ??= []).Add(error);
            }
        }
        try
        {
            setProgress(succeeded ? 100 : Percentage(processed, total));
        }
        catch (Exception error)
        {
            (failures ??= []).Add(error);
        }
        if (failures is { Count: 1 })
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures is { Count: > 1 })
        {
            throw new AggregateException("Archive terminal progress observers failed.", failures);
        }
    }

    /// <summary>Converts the historical callback count to the progress control's bounded percentage.</summary>
    /// <param name="processed">The retained nonnegative processed count.</param>
    /// <param name="total">The reported total, or zero when no callback has run.</param>
    /// <returns>A percentage between zero and 100, or zero for an unknown total.</returns>
    private static double Percentage(int processed, int total) =>
        total > 0 ? Math.Clamp((double)processed / total * 100, 0, 100) : 0;
}

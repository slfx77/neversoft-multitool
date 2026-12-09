// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Operations;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     BMT's default extraction for the checked files no section converts: each file written as it is, in turn, under
///     its tree path (<see cref="FilesOriginalExport" />), with window progress, the page's bar and a status line. A
///     copy takes the leases of its files, which the page holds from the moment Extract is pressed, and releases them
///     after it drains, so it runs to the end after Explore replaces the source; a file that fails is traced and
///     reported with its reason to the Extract's results (<see cref="FilesExtractionResults" />), and the others are
///     still written. The Extract ends with one summary for all its parts (<see cref="FilesExtractionRun" />).
/// </summary>
/// <remarks>
///     Use on the UI thread. One copy runs at a time. It shares the page's bar and text with the conversions; the page
///     runs them one after the other.
/// </remarks>
internal sealed class FilesOriginalExtraction : IAsyncDisposable
{
    private readonly ExclusiveWorkflowOperation _operation;
    private readonly ProgressBar _progress;
    private readonly TextBlock _statusText;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: CopyAsync owns and disposes the copy's source it publishes here.")]
    private CancellationTokenSource? _cts;

    private bool _disposed;
    private NativeExportJobStatus? _jobStatus;
    private long? _presented;
    private FilesExtractionResults? _results;
    private long _revision;

    /// <summary>Connects the page's progress bar and status text; nothing runs until <see cref="RunAsync" />.</summary>
    /// <param name="progress">The page's progress bar.</param>
    /// <param name="statusText">The text under it.</param>
    /// <param name="changed">Refreshes Extract and Cancel when a copy starts or ends.</param>
    internal FilesOriginalExtraction(ProgressBar progress, TextBlock statusText, Action changed)
    {
        _progress = progress;
        _statusText = statusText;
        _operation = new ExclusiveWorkflowOperation(changed, changed, error =>
        {
            Trace.TraceError("Extraction failed: {0}", error);
            _results?.Fault("Files.Extract.Failed", error.Message);
        });
    }

    /// <summary>Whether a copy runs.</summary>
    internal bool IsBusy => _operation.IsBusy;

    /// <summary>Uses the window's language for the progress text, once.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        if (!_disposed && _jobStatus is null)
        {
            _jobStatus = new NativeExportJobStatus(_progress, _statusText, localization);
        }
    }

    /// <summary>
    ///     Starts a copy unless one runs; its progress goes to the pane's lasting status while it is the newest, and
    ///     each file's outcome to the Extract's results. The copy takes the leases: they are released after it drains,
    ///     or at once when it is refused.
    /// </summary>
    /// <param name="export">The planned copy.</param>
    /// <param name="leases">The leases of every file of the copy, held by the caller until now.</param>
    /// <param name="paneStatus">The pane's first status, which outlives the source.</param>
    /// <param name="shown">
    ///     Whether the source the copy was planned for is still the one the page shows. It is asked as the copy starts:
    ///     one that starts after another source was opened runs without the page's bar and text.
    /// </param>
    /// <param name="results">The Extract's results, which each file and a failure of the copy as a whole go to.</param>
    /// <returns>Completion after the copy, the release of its leases and its presentation settle.</returns>
    internal async Task RunAsync(FilesOriginalExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices paneStatus, Func<bool> shown, FilesExtractionResults results)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(leases);
        ArgumentNullException.ThrowIfNull(paneStatus);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(results);
        var started = false;
        if (!_disposed && !_operation.IsBusy)
        {
            var revision = ++_revision;
            var status = paneStatus.WithStatusAuthority(() => !_disposed && revision == _revision,
                token: CancellationToken.None);
            _results = results;
            await _operation.RunAsync(() =>
            {
                started = true;
                return CopyAsync(export, leases, status, revision, shown, results);
            });
        }

        if (!started)
        {
            // Refused: nothing reads the files, so their leases go now.
            await leases.DisposeAsync();
        }
    }

    /// <summary>Asks the running copy to stop after its current file; the files written so far remain.</summary>
    internal void Cancel() => _cts?.Cancel();

    /// <summary>Hides the progress of the source being replaced without stopping its copy.</summary>
    /// <returns>Completion; a failure of the progress controls is returned in it.</returns>
    internal Task ResetAsync()
    {
        _presented = null;
        try
        {
            _jobStatus?.Clear();
            if (!_disposed)
            {
                _statusText.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception error)
        {
            return Task.FromException(error);
        }

        return Task.CompletedTask;
    }

    /// <summary>Cancels and drains the copy, then retires its progress; failures are thrown together.</summary>
    /// <returns>Completion after every owner was visited.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<Exception> failures = [];
        try
        {
            if (_cts is { } running)
            {
                await running.CancelAsync();
            }

            await _operation.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            _jobStatus?.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files extraction could not be retired.", failures);
        }
    }

    /// <summary>Writes the files in turn, reporting each one, releases their leases, and shows the outcome.</summary>
    /// <param name="export">The planned copy.</param>
    /// <param name="leases">The files' leases, released here after the last file stopped.</param>
    /// <param name="status">This copy's status authority.</param>
    /// <param name="revision">This copy's admission.</param>
    /// <param name="shown">Whether its source is still the one the page shows; asked once, as the files start.</param>
    /// <param name="results">The Extract's results.</param>
    /// <returns>Completion after the files and the presentation settle.</returns>
    private async Task CopyAsync(FilesOriginalExport export, BrowseLeaseSet leases,
        ScopedWindowWorkflowServices status, long revision, Func<bool> shown, FilesExtractionResults results)
    {
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var total = export.Files.Count;
        var tally = new CopyTally(total, 0, 0);
        long nativeRevision = 0;
        Exception? operationFailure = null;
        List<Exception> presentationFailures = [];
        if (_disposed || _jobStatus is not { } jobStatus)
        {
            await leases.DisposeAsync();
            return;
        }

        // Started after the person opened another source: the window status and progress still follow it.
        _presented = shown() ? revision : null;
        try
        {
            _cts = cts;
            using var scope = status.BeginProgressResource("Progress.ExtractingFiles");
            nativeRevision = jobStatus.Begin(total, presentationFailures.Add);
            try
            {
                if (CanPresent(revision))
                {
                    _statusText.Visibility = Visibility.Visible;
                }
                else
                {
                    // A source change reentered meanwhile; the accepted copy keeps its leases.
                    jobStatus.Clear();
                }
            }
            catch (Exception error)
            {
                presentationFailures.Add(error);
            }

            for (var index = 0; index < total; index++)
            {
                token.ThrowIfCancellationRequested();
                var file = index;
                var path = export.Files[index].Path;
                try
                {
                    // An archive entry may be decoded before the first byte is read, so the copy runs on a worker.
                    await Task.Run(() => export.CopyAsync(file, token), token);
                    tally = tally with { Written = tally.Written + 1 };
                    results.Written(path);
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    // One file's failure is reported with its reason; the others are still written.
                    Trace.TraceError("Extracting {0} failed: {1}", path, error);
                    results.Failed(path, error.Message);
                }

                tally = tally with { Processed = tally.Processed + 1 };
                scope.Report(tally.Processed, total);
                jobStatus.Report(nativeRevision, tally.Processed);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The files written so far remain; nothing partial was published.
        }
        catch (Exception error)
        {
            operationFailure = error;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
            }
        }

        try
        {
            await leases.DisposeAsync();
        }
        catch (Exception error)
        {
            operationFailure = operationFailure is null
                ? error
                : new AggregateException("Extraction and the release of its files failed.", operationFailure, error);
        }

        // The Extract's one summary, of every part, follows its last part (FilesExtractionRun).
        ShowOutcome(jobStatus, nativeRevision, revision, tally, token.IsCancellationRequested, operationFailure,
            presentationFailures);
    }

    /// <summary>
    ///     Completes the inline progress and keeps the bar on screen at the share of files done, as the conversions do,
    ///     then throws the copy's failure with any presentation failure.
    /// </summary>
    /// <param name="jobStatus">The page's progress owner.</param>
    /// <param name="nativeRevision">The progress owner's revision for this copy.</param>
    /// <param name="revision">This copy's admission.</param>
    /// <param name="tally">The files planned, done and written.</param>
    /// <param name="cancelled">Whether Cancel stopped this copy.</param>
    /// <param name="operationFailure">The copy's failure, or null; thrown with any presentation failure.</param>
    /// <param name="presentationFailures">Failures of the progress controls.</param>
    private void ShowOutcome(NativeExportJobStatus jobStatus, long nativeRevision, long revision, CopyTally tally,
        bool cancelled, Exception? operationFailure, List<Exception> presentationFailures)
    {
        var outcome = OperationJobOutcome.Completed;
        if (operationFailure is not null || presentationFailures.Count > 0)
        {
            outcome = OperationJobOutcome.Faulted;
        }
        else if (cancelled)
        {
            outcome = OperationJobOutcome.Canceled;
        }

        try
        {
            jobStatus.Complete(nativeRevision, tally.Processed, tally.Written, outcome,
                operationFailure?.Message ?? presentationFailures.FirstOrDefault()?.Message);
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

        try
        {
            // Shared hides a terminal bar; the page keeps the share of files done on screen, as the conversions do.
            Present(revision, () => _progress.Maximum = 100);
            Present(revision, () => _progress.Value = 100.0 * tally.Processed / Math.Max(tally.Planned, 1));
            Present(revision, () => _progress.Visibility = Visibility.Visible);
        }
        catch (Exception error)
        {
            presentationFailures.Add(error);
        }

        if (presentationFailures.Count > 0)
        {
            if (operationFailure is not null)
            {
                presentationFailures.Insert(0, operationFailure);
            }

            operationFailure = presentationFailures.Count == 1 ? presentationFailures[0]
                : new AggregateException("Extraction presentation failed.", presentationFailures);
        }

        if (operationFailure is not null)
        {
            ExceptionDispatchInfo.Throw(operationFailure);
        }
    }

    /// <summary>Whether this copy's progress is still the one shown: no newer export, no source change.</summary>
    /// <param name="revision">The copy's admission.</param>
    /// <returns>True while it may change the bar and the text.</returns>
    private bool CanPresent(long revision) => !_disposed && _presented == revision;

    /// <summary>Changes one progress property while this copy's progress is shown.</summary>
    /// <param name="revision">The copy's admission.</param>
    /// <param name="change">The change.</param>
    private void Present(long revision, Action change)
    {
        if (CanPresent(revision))
        {
            change();
        }
    }

    /// <summary>The counts one copy ends with.</summary>
    /// <param name="Planned">The files planned.</param>
    /// <param name="Processed">The files done, written or failed.</param>
    /// <param name="Written">The files written.</param>
    private readonly record struct CopyTally(int Planned, int Processed, int Written);
}

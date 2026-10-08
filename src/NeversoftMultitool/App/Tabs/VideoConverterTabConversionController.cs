using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Owns the video pane's shared batch job, source lease and guarded native progress publication.</summary>
/// <remarks>Entry points run on the pane's UI thread. Archive entries must belong to the retained Explore source.</remarks>
internal sealed class VideoConverterTabConversionController : IDisposable, IAsyncDisposable
{
    private readonly OperationCoordinator _operations = new();
    private Task _activeTask = Task.CompletedTask;

    /// <summary>Stops publication and requests cancellation without disposing resources still used by the worker.</summary>
    public void Dispose() => _operations.Dispose();

    /// <summary>Cancels the exact owned job and waits for converters, source leases and UI cleanup to finish.</summary>
    /// <returns>The retained execution task, including any unexpected converter failure.</returns>
    public async ValueTask DisposeAsync()
    {
        try { Dispose(); }
        finally { await _activeTask; }
    }

    /// <summary>Captures checked rows once and starts a job only after the prior job has finished unwinding.</summary>
    /// <param name="entries">The browser's original rows; later search or checks do not change the accepted job.</param>
    /// <param name="outputDir">The current destination, captured before execution.</param>
    /// <param name="dispatcher">The pane's native UI dispatcher.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversionProgress">The native batch progress display.</param>
    /// <param name="snapshot">The actual Explore snapshot; null is supported only for standalone loose files.</param>
    /// <returns>The retained task; concurrent activation observes the existing job instead of duplicating output writes.</returns>
    public Task ConvertAsync(IReadOnlyList<SfdFileEntry> entries, string outputDir, DispatcherQueue dispatcher,
        Button convertButton, Button cancelButton, ProgressBar conversionProgress, BrowserSnapshot? snapshot = null)
    {
        if (!_activeTask.IsCompleted)
        {
            return _activeTask;
        }
        if (entries.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return Task.CompletedTask;
        }
        var items = entries.Where(static entry => entry.IsChecked).ToArray();
        if (items.Length == 0)
        {
            MainWindow.Instance?.SetStatus("No files checked for conversion.");
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeTask = completion.Task;
        _ = FinishAsync(RunAsync(items, outputDir, dispatcher, convertButton, cancelButton, conversionProgress, snapshot), completion);
        return _activeTask;
    }

    /// <summary>Completes the task published before any row notification can reenter conversion or shutdown.</summary>
    /// <param name="execution">The owned execution, including source lease cleanup.</param>
    /// <param name="completion">The already-published completion owner observed by activation, cancellation and disposal.</param>
    /// <returns>Completion after transferring the original terminal state without leaving an unobserved worker failure.</returns>
    private static async Task FinishAsync(Task execution, TaskCompletionSource completion)
    {
        try
        {
            await execution.ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    /// <summary>Requests cancellation and keeps the conversion controls busy until the worker has actually stopped.</summary>
    /// <returns>Completion of the current job's cancellation and cleanup.</returns>
    public Task CancelAsync()
    {
        _operations.CancelCurrent();
        return _activeTask;
    }

    /// <summary>Runs shared execution with immutable plans, inline observations and one independently retained source lease.</summary>
    /// <param name="items">The accepted checked rows in stable source order.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="dispatcher">The native dispatcher used only for guarded, small UI mutations.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversionProgress">The native batch progress display.</param>
    /// <param name="snapshot">The actual source owner; its browsing token is not linked to this independent job.</param>
    /// <returns>Completion after the worker and all source ownership have ended.</returns>
    private async Task RunAsync(SfdFileEntry[] items, string outputDir, DispatcherQueue dispatcher,
        Button convertButton, Button cancelButton, ProgressBar conversionProgress, BrowserSnapshot? snapshot)
    {
        await using var sourceLease = snapshot?.AcquireLease();
        foreach (var item in items)
        {
            if (item.Source is ArchiveAssetSource archiveEntry
                && (snapshot?.Source is not ExploreArchiveSource owner || !owner.Owns(archiveEntry)))
            {
                throw new InvalidOperationException("An archive conversion must retain the source that owns its entry.");
            }
        }
        var operation = _operations.Begin();
        var token = operation.Token;
        var completedIndex = -1;
        var completedItems = new List<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>();
        try
        {
            foreach (var entry in items)
            {
                entry.Status = ExtractionStatus.Pending;
                entry.ConvertProgress = 0;
            }
            convertButton.Visibility = Visibility.Collapsed;
            cancelButton.Visibility = Visibility.Visible;
            conversionProgress.Visibility = Visibility.Visible;
            conversionProgress.Value = 0;
            using var scope = GlobalProgress.Begin("Converting videos");
            var stopwatch = Stopwatch.StartNew();
            var outputStems = VideoOutputStemPlanner.Plan(items.Select(static entry =>
                new VideoOutputStemInput(entry.FileName, entry.RelativePath)).ToArray());
            var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(
                items.Select((entry, index) => new VideoConversionRequest(entry.Source, entry.FileName,
                    entry.RelativePath, outputDir, outputStems[index], new VideoConversionProgress(progress =>
                    {
                        operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            if (Volatile.Read(ref completedIndex) < index)
                            {
                                scope.Report((index + progress) / items.Length);
                            }
                        });
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            if (Volatile.Read(ref completedIndex) < index)
                            {
                                entry.ConvertProgress = progress * 100;
                            }
                        }));
                    }))),
                starting: (index, _) => dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                    items[index].Status = ExtractionStatus.Processing)),
                completed: completed =>
                {
                    completedItems.Add(completed);
                    Volatile.Write(ref completedIndex, completed.Index);
                    operation.TryApplyUnlessCancellationRequested(() => scope.Report(completed.Index + 1, items.Length));
                    dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                    {
                        items[completed.Index].Status = completed.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                        conversionProgress.Value = Math.Max(conversionProgress.Value,
                            (double)(completed.Index + 1) / items.Length * 100);
                    }));
                });
            var registry = VideoConversionOperations.Create();
            var results = await Task.Run(() => registry.ExecuteAsync<
                SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
                IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
                VideoConversionOperations.BatchId, request, token), token);
            operation.TryApplyUnlessCancellationRequested(() =>
            {
                conversionProgress.Value = 100;
                MainWindow.Instance?.SetStatus(
                    $"Converted {results.Count(static result => result.Result.Success)}/{items.Length} files in {stopwatch.Elapsed.TotalSeconds:F2}s");
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            operation.TryApply(() => MainWindow.Instance?.SetStatus("Conversion cancelled"));
        }
        finally
        {
            // The worker has terminated. Reconcile delivered results even when queued callbacks have not run.
            operation.Complete(() =>
            {
                foreach (var entry in items)
                {
                    entry.Status = ExtractionStatus.Pending;
                }
                foreach (var completed in completedItems)
                {
                    items[completed.Index].Status = completed.Result.Success ? ExtractionStatus.Done : ExtractionStatus.Error;
                }
                cancelButton.Visibility = Visibility.Collapsed;
                convertButton.Visibility = Visibility.Visible;
            });
        }
    }
}

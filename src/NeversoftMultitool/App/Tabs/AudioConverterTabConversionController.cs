using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>Owns one audio conversion job and drains its decoder work before source retirement.</summary>
/// <remarks>Entry points run on the pane's UI thread; dispatcher callbacks publish only for the current job.</remarks>
internal sealed class AudioConverterTabConversionController : IAsyncDisposable
{
    private readonly OperationCoordinator _operations = new();
    private Task _activeTask = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Closes admission, cancels the current job and waits for decoder work and cleanup.</summary>
    /// <returns>Completion after the captured job has released its cancellation source.</returns>
    public async ValueTask DisposeAsync()
    {
        var activeTask = _activeTask;
        _disposed = true;
        try
        {
            _operations.Dispose();
        }
        finally
        {
            await DrainCapturedJobAsync(activeTask);
        }
    }

    /// <summary>Requests cancellation without releasing resources still used by the conversion worker.</summary>
    /// <remarks>Source owners must await <see cref="CancelAndDrainAsync"/> before releasing archive or decoder state.</remarks>
    internal void CancelCurrent() => _operations.CancelCurrent();

    /// <summary>Cancels exactly the admitted job and waits for its complete execution and cleanup.</summary>
    /// <returns>The captured job's terminal state, including unexpected converter failures.</returns>
    public async Task CancelAndDrainAsync()
    {
        var activeTask = _activeTask;
        try
        {
            _operations.CancelCurrent();
        }
        finally
        {
            await DrainCapturedJobAsync(activeTask);
        }
    }

    /// <summary>Observes one terminal job without leaving its old failure attached to future source resets.</summary>
    /// <param name="activeTask">The exact execution captured before cancellation or disposal.</param>
    /// <returns>The captured execution's original terminal state; later resets can retry resource cleanup independently.</returns>
    private async Task DrainCapturedJobAsync(Task activeTask)
    {
        try
        {
            await activeTask;
        }
        finally
        {
            if (ReferenceEquals(_activeTask, activeTask) && activeTask.IsCompleted)
            {
                _activeTask = Task.CompletedTask;
            }
        }
    }

    /// <summary>Captures the selected batch and starts one conversion with retained output options.</summary>
    /// <param name="parentFiles">The original selected rows, independent of later filtering or preview selection.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="vabSampleRate">The requested VAB sample rate.</param>
    /// <param name="dispatcher">The native dispatcher for guarded progress updates.</param>
    /// <param name="convertButton">The workflow's conversion control.</param>
    /// <param name="cancelButton">The workflow's cancellation control.</param>
    /// <param name="conversionProgress">The native progress display.</param>
    /// <returns>The complete job task; repeated activation observes an existing job without overlapping writes.</returns>
    public Task ConvertAsync(
        IReadOnlyList<AudioFileEntry> parentFiles,
        string outputDir,
        int vabSampleRate,
        DispatcherQueue dispatcher,
        Button convertButton,
        Button cancelButton,
        ProgressBar conversionProgress)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        if (!_activeTask.IsCompleted)
        {
            return _activeTask;
        }
        if (parentFiles.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return Task.CompletedTask;
        }

        var entries = parentFiles.ToArray();
        var midiOptions = MidiRenderOptions.FromSettings();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeTask = completion.Task;
        _ = FinishAsync(RunAsync(entries, outputDir, vabSampleRate, midiOptions, dispatcher,
            convertButton, cancelButton, conversionProgress), completion);
        return completion.Task;
    }

    /// <summary>Transfers execution's terminal state to the task published before row callbacks can reenter.</summary>
    /// <param name="execution">The complete conversion and its resource cleanup.</param>
    /// <param name="completion">The completion owner already exposed to cancellation and shutdown.</param>
    /// <returns>Completion after the worker result or original failure has been observed.</returns>
    private static async Task FinishAsync(Task execution, TaskCompletionSource completion)
    {
        try
        {
            await execution.ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    /// <summary>Runs the captured batch and keeps its cancellation source alive through the terminal UI cleanup.</summary>
    /// <param name="entries">The captured original rows.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="vabSampleRate">The captured VAB sample rate.</param>
    /// <param name="midiOptions">The captured MIDI rendering settings.</param>
    /// <param name="dispatcher">The native dispatcher for guarded notifications.</param>
    /// <param name="convertButton">The conversion control restored after the worker stops.</param>
    /// <param name="cancelButton">The cancellation control hidden after the worker stops.</param>
    /// <param name="conversionProgress">The native batch progress display.</param>
    /// <returns>Completion after converters and terminal cleanup have finished.</returns>
    private async Task RunAsync(AudioFileEntry[] entries, string outputDir, int vabSampleRate,
        MidiRenderOptions midiOptions, DispatcherQueue dispatcher, Button convertButton,
        Button cancelButton, ProgressBar conversionProgress)
    {
        var operation = _operations.Begin();
        var token = operation.Token;
        var completed = new List<(AudioFileEntry Entry, int Samples, string? Details, ExtractionStatus Status)>();
        var filesProcessed = 0;
        var totalFiles = entries.Length;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            foreach (var file in entries)
            {
                file.SampleCount = 0;
                file.Status = ExtractionStatus.Pending;
            }
            convertButton.Visibility = Visibility.Collapsed;
            cancelButton.Visibility = Visibility.Visible;
            conversionProgress.Visibility = Visibility.Visible;
            conversionProgress.Value = 0;
            using var scope = GlobalProgress.Begin("Converting audio files");
            var outputStems = AudioOutputStemPlanner.Plan(entries
                .Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath)).ToArray());

            await Task.Run(() =>
            {
                var midiOutputs = entries.Select((entry, index) => (entry, index))
                    .Where(item => item.entry.AudioFormat == "MIDI")
                    .SelectMany(item => new[]
                    {
                        Path.Combine(outputDir, outputStems[item.index] + ".wav"),
                        Path.Combine(outputDir, outputStems[item.index] + ".json")
                    }).ToArray();
                if (midiOutputs.Length > 0)
                {
                    MidiAudio.Preflight(entries.Select(entry => entry.Source), midiOutputs, midiOptions, token);
                }

                var smafOutputs = entries.Select((entry, index) => (entry, index))
                    .Where(item => item.entry.AudioFormat == "SMAF")
                    .SelectMany(item => new[]
                    {
                        Path.Combine(outputDir, outputStems[item.index] + ".wav"),
                        Path.Combine(outputDir, outputStems[item.index] + ".json")
                    }).ToArray();
                if (smafOutputs.Length > 0)
                {
                    SmafAudio.Preflight(entries.Select(entry => entry.Source), smafOutputs, token);
                }

                NokiaOtaOutputProtection.Preflight(entries.Select(entry => entry.Source),
                    entries.Select((entry, index) => (entry, index)).Where(item => item.entry.AudioFormat == "OTA")
                        .Select(item => Path.Combine(outputDir, outputStems[item.index] + ".wav")), token);
                for (var entryIndex = 0; entryIndex < entries.Length; entryIndex++)
                {
                    token.ThrowIfCancellationRequested();

                    var entry = entries[entryIndex];
                    dispatcher.TryEnqueue(() =>
                    {
                        operation.TryApplyUnlessCancellationRequested(() =>
                            entry.Status = ExtractionStatus.Processing);
                    });

                    try
                    {
                        var result = AudioConverterTabOperations.ConvertFile(
                            entry,
                            outputDir,
                            vabSampleRate,
                            outputStems[entryIndex],
                            midiOptions,
                            token);
                        var status = (result.Skipped, result.Success) switch
                        {
                            (true, _) => ExtractionStatus.Skipped,
                            (_, true) => ExtractionStatus.Done,
                            _ => ExtractionStatus.Error
                        };
                        var details = result.ErrorMessage ?? result.Notice;
                        completed.Add((entry, result.SamplesWritten, details, status));
                        token.ThrowIfCancellationRequested();

                        var processed = Interlocked.Increment(ref filesProcessed);
                        scope.Report(processed, totalFiles);
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            entry.SampleCount = result.SamplesWritten;
                            entry.Details = details;
                            entry.Status = status;
                            conversionProgress.Value = (double)processed / totalFiles * 100;
                        }));
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        completed.Add((entry, 0, ex.Message, ExtractionStatus.Error));
                        var processed = Interlocked.Increment(ref filesProcessed);
                        scope.Report(processed, totalFiles);
                        dispatcher.TryEnqueue(() => operation.TryApplyUnlessCancellationRequested(() =>
                        {
                            entry.Details = ex.Message;
                            entry.Status = ExtractionStatus.Error;
                            conversionProgress.Value = (double)processed / totalFiles * 100;
                        }));
                    }
                }
            }, token);

            stopwatch.Stop();
            operation.TryApplyUnlessCancellationRequested(() =>
            {
                conversionProgress.Value = 100;
                MainWindow.Instance?.SetStatus(
                    $"Converted {filesProcessed} files in {stopwatch.Elapsed.TotalSeconds:F2}s");
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            operation.TryApply(() => MainWindow.Instance?.SetStatus(
                "Conversion cancelled; completed outputs were retained."));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            operation.TryApplyUnlessCancellationRequested(() =>
            {
                foreach (var entry in entries)
                {
                    entry.Details = ex.Message;
                    entry.Status = ExtractionStatus.Error;
                }
                MainWindow.Instance?.SetStatus($"Audio conversion failed: {ex.Message}");
            });
        }
        finally
        {
            operation.Complete(() =>
            {
                // Reconcile completed items even if their dispatcher callbacks have not run yet.
                foreach (var result in completed)
                {
                    result.Entry.SampleCount = result.Samples;
                    result.Entry.Details = result.Details;
                    result.Entry.Status = result.Status;
                }
                cancelButton.Visibility = Visibility.Collapsed;
                convertButton.Visibility = Visibility.Visible;
            });
        }
    }

    /// <summary>Requests user cancellation while keeping controls busy until decoding has actually stopped.</summary>
    /// <param name="convertButton">The existing conversion control, restored by the admitted job's cleanup.</param>
    /// <param name="cancelButton">The existing cancellation control, hidden by the admitted job's cleanup.</param>
    /// <returns>Completion after the exact admitted job finishes unwinding.</returns>
    public Task CancelAsync(Button convertButton, Button cancelButton) => CancelAndDrainAsync();
}

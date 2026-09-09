using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

internal sealed class AudioConverterTabConversionController : IDisposable
{
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _currentJob;
    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        CancelCurrent();
    }

    internal void CancelCurrent()
    {
        _currentJob = null;
        _cts?.Cancel();
    }

    public async Task ConvertAsync(
        IReadOnlyList<AudioFileEntry> parentFiles,
        string outputDir,
        int vabSampleRate,
        DispatcherQueue dispatcher,
        Button convertButton,
        Button cancelButton,
        ProgressBar conversionProgress)
    {
        if (_disposed || parentFiles.Count == 0 || string.IsNullOrEmpty(outputDir))
        {
            return;
        }

        var previousCts = _cts;
        if (previousCts != null)
        {
            await previousCts.CancelAsync();
        }

        var cts = new CancellationTokenSource();
        _cts = cts;
        _currentJob = cts;

        foreach (var file in parentFiles)
        {
            file.SampleCount = 0;
            file.Status = ExtractionStatus.Pending;
        }

        convertButton.Visibility = Visibility.Collapsed;
        cancelButton.Visibility = Visibility.Visible;
        conversionProgress.Visibility = Visibility.Visible;
        conversionProgress.Value = 0;

        using var scope = GlobalProgress.Begin("Converting audio files");

        var stopwatch = Stopwatch.StartNew();
        var filesProcessed = 0;
        var totalFiles = parentFiles.Count;
        var token = cts.Token;
        var entries = parentFiles.ToList();
        var midiOptions = MidiRenderOptions.FromSettings();
        var outputStems = AudioOutputStemPlanner.Plan(entries
            .Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath))
            .ToList());

        try
        {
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
                for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                {
                    token.ThrowIfCancellationRequested();

                    var entry = entries[entryIndex];
                    dispatcher.TryEnqueue(() =>
                    {
                        if (IsCurrent(cts, token))
                        {
                            entry.Status = ExtractionStatus.Processing;
                        }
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
                        token.ThrowIfCancellationRequested();

                        var processed = Interlocked.Increment(ref filesProcessed);
                        scope.Report(processed, totalFiles);
                        dispatcher.TryEnqueue(() =>
                        {
                            if (!IsCurrent(cts, token))
                            {
                                return;
                            }

                            entry.SampleCount = result.SamplesWritten;
                            entry.Details = result.ErrorMessage ?? result.Notice;
                            entry.Status = (result.Skipped, result.Success) switch
                            {
                                (true, _) => ExtractionStatus.Skipped,
                                (_, true) => ExtractionStatus.Done,
                                _ => ExtractionStatus.Error
                            };
                            conversionProgress.Value = (double)processed / totalFiles * 100;
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var processed = Interlocked.Increment(ref filesProcessed);
                        scope.Report(processed, totalFiles);
                        dispatcher.TryEnqueue(() =>
                        {
                            if (!IsCurrent(cts, token))
                            {
                                return;
                            }

                            entry.Details = ex.Message;
                            entry.Status = ExtractionStatus.Error;
                            conversionProgress.Value = (double)processed / totalFiles * 100;
                        });
                    }
                }
            }, token);

            stopwatch.Stop();
            if (!IsCurrent(cts, token))
            {
                return;
            }

            conversionProgress.Value = 100;
            MainWindow.Instance?.SetStatus(
                $"Converted {filesProcessed} files in {stopwatch.Elapsed.TotalSeconds:F2}s");
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && ReferenceEquals(_currentJob, cts))
            {
                MainWindow.Instance?.SetStatus("Conversion cancelled; completed outputs were retained.");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (!IsCurrent(cts, token))
            {
                return;
            }

            foreach (var entry in entries)
            {
                entry.Details = ex.Message;
                entry.Status = ExtractionStatus.Error;
            }

            MainWindow.Instance?.SetStatus($"Audio conversion failed: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                if (!_disposed)
                {
                    cancelButton.Visibility = Visibility.Collapsed;
                    convertButton.Visibility = Visibility.Visible;
                }
            }

            cts.Dispose();
        }
    }

    public async Task CancelAsync(Button convertButton, Button cancelButton)
    {
        var cts = _cts;
        if (cts != null)
        {
            await cts.CancelAsync();
        }

        if (!_disposed && ReferenceEquals(_currentJob, cts))
        {
            cancelButton.Visibility = Visibility.Collapsed;
            convertButton.Visibility = Visibility.Visible;
            MainWindow.Instance?.SetStatus("Conversion cancelled; completed outputs were retained.");
        }
    }

    private bool IsCurrent(CancellationTokenSource cts, CancellationToken token) =>
        !_disposed && ReferenceEquals(_currentJob, cts) && !token.IsCancellationRequested;
}

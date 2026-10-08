namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Source-level contracts for the Windows Audio tab, which is excluded from the
///     portable test target. These assert adapter wiring, not executed WinUI,
///     MediaPlayer playback, rendered PCM correctness, or native PSY-Q fidelity.
///     The shared SEQ adapter and synthesizer have separate behavioral tests.
/// </summary>
public sealed class SeqAudioGuiSourceContractTests
{
    [Fact]
    public void SeqCandidates_ReachTheContentProbeBeforeFolderRowsArePublished()
    {
        var operations = ReadApp("AudioConverterTabOperations.cs");
        var extensions = Between(operations, "private static readonly string[] SupportedExtensions",
            "public static bool IsAudioFile(string path)");
        Assert.Contains("\".seq\"", extensions);
        Assert.Contains("\".seq\" => \"SEQ\"", Method(operations, "public static string DetectFormat("));

        var tab = ReadApp("AudioConverterTab.xaml.cs");
        Assert.Contains("LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false)", tab);
        var folder = Method(tab, "private static AudioScanResult ScanFolder(");
        AssertBefore(folder, "FindAudioFiles(", "FormatProbe.ProbeAudio(file)");
        var probeDecision = Between(folder, "var probe = FormatProbe.ProbeAudio(file);",
            "supported.Add(file)");
        Assert.Contains("probe.Support == FormatProbe.FormatSupport.Unsupported", probeDecision);
        Assert.Contains("unsupported.Add(", probeDecision);
        Assert.Contains("probe.UnsupportedReason", probeDecision);
        Assert.Contains("continue;", probeDecision);
        Assert.Contains("supported.Add(file)", folder);
        var publication = Method(tab, "private async Task RunAudioScanAsync(");
        AssertBefore(publication, "ScanFolder(path, source, token)", "ScanSummaryDialog.ShowIfNeeded(");
        AssertBefore(publication, "ScanSummaryDialog.ShowIfNeeded(", "source.CompleteScan()");
        AssertBefore(publication, "source.CompleteScan()", "_browser.ReplaceItemsAsync(scan.Entries, source)");
    }

    [Fact]
    public void FolderProbe_RoutesSeqToParsingRatherThanExtensionOnlyOrHeaderlessSupport()
    {
        var source = ReadSource("Core/FormatProbeAudio.cs");
        var dispatch = Method(source, "public static FormatProbe.FormatProbeResult Probe(");
        Assert.Contains("\".seq\" => ProbeSeqFile(filePath)", dispatch);
        AssertBefore(dispatch, "\".seq\" => ProbeSeqFile(filePath)", "_ => ProbeHeaderlessAudio(filePath)");

        var probe = Method(source, "private static FormatProbe.FormatProbeResult ProbeSeqFile(");
        Assert.Contains("SeqFile.Parse(", probe);
        Assert.Contains("File.ReadAllBytes(filePath)", probe);
        Assert.Contains("FormatProbe.FormatSupport.Supported", probe);
        Assert.Contains("FormatProbe.FormatSupport.Unsupported", probe);
        Assert.Contains("pQES", probe);
        Assert.Contains("IOException", probe);
        Assert.Contains("UnauthorizedAccessException", probe);
        Assert.DoesNotContain("ProbeExtensionOnlyFile", probe);
        Assert.DoesNotContain("SeqSynthesizer.Render", probe);
        Assert.DoesNotContain("TryReadCompanion", probe);
        Assert.DoesNotContain("SeqExtractor.ConvertToWav", probe);
    }

    [Fact]
    public void GuiSeqAdapter_DelegatesTheOriginalAssetSourceAndBytesToTheSharedCoreAdapter()
    {
        var adapter = Method(ReadApp("AudioConverterTabOperations.cs"),
            "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,", adapter);
        Assert.Contains("{ Payload = payload }", adapter);
        Assert.Contains("AudioConversionOperation.Execute(request, cancellationToken)", adapter);
        Assert.DoesNotContain("TryReadCompanion", adapter);
        Assert.DoesNotContain("File.ReadAllBytes", adapter);
        Assert.DoesNotContain("FileSystemAssetSource", adapter);
        Assert.DoesNotContain("VabProgramSet.Parse", adapter);
        Assert.DoesNotContain("SeqSynthesizer.Render", adapter);
        Assert.DoesNotContain("WavWriter", adapter);
        var dispatch = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult ConvertPayload(");
        Assert.Contains("\"SEQ\" => SeqExtractor.ConvertToWav(request.Source, data, stem, output, cancellationToken)", dispatch);
        Assert.DoesNotContain("TryReadCompanion", dispatch);
        Assert.DoesNotContain("FileSystemAssetSource", dispatch);
        Assert.DoesNotContain("VabProgramSet.Parse", dispatch);
        Assert.DoesNotContain("SeqSynthesizer.Render", dispatch);
        Assert.DoesNotContain("WavWriter", dispatch);
    }

    [Fact]
    public void BatchAndPreview_KeepMobileHandheldStandardDispatchBeforePsyQSeq()
    {
        var operations = ReadApp("AudioConverterTabOperations.cs");
        var batch = Method(operations, "public static AudioConvertResult ConvertFile(");
        AssertBefore(batch, "var data = source.ReadBytes()", "payload: data");
        Assert.Contains("_ => ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions, payload: data,", batch);
        var preview = Method(operations, "private static string? ConvertFilePreview(");
        AssertBefore(preview, "var data = parent.Source.ReadBytes()", "ConvertResolved(parent, tempDir, stem, payload: data");
        var admission = Between(preview, "var result = parent.AudioFormat", "cancellationToken.ThrowIfCancellationRequested();");
        Assert.Contains("or \"SEQ\"", admission);
        foreach (var bank in new[] { "VAB", "KAT", "FSB3", "Zodiac SFX", "THAW XMA", "GAX", "N64 ROM" })
        {
            Assert.DoesNotContain("\"" + bank + "\"", admission);
        }
        var dispatch = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult Convert(");
        AssertBefore(dispatch, "MobileAudioFormatSupport.ConvertToWav(", "HandheldAudioFormatSupport.ConvertToWav(");
        AssertBefore(dispatch, "HandheldAudioFormatSupport.ConvertToWav(", "StandardAudioFormatSupport.ConvertToWav(");
        AssertBefore(dispatch, "StandardAudioFormatSupport.ConvertToWav(", "ConvertPayload(request, data, cancellationToken)");
    }

    [Fact]
    public void GuiAndCliSeqConversion_PropagateCallerTokensToEverySeqEntryPoint()
    {
        var operations = ReadApp("AudioConverterTabOperations.cs");
        var guiBatch = Method(operations, "public static AudioConvertResult ConvertFile(");
        Assert.Contains("CancellationToken cancellationToken = default", guiBatch);
        ContainsCode(guiBatch, "_ => ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions, payload: data, cancellationToken: cancellationToken)");
        var guiPreview = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("CancellationToken cancellationToken = default", guiPreview);
        Assert.Contains("ConvertFilePreview(parent, conversionDir, midiOptions, cancellationToken)", guiPreview);
        var filePreview = Method(operations, "private static string? ConvertFilePreview(");
        Assert.Contains("MidiRenderOptions? midiOptions,\n        CancellationToken cancellationToken)",
            filePreview);
        Assert.Contains("ConvertResolved(parent, tempDir, stem, payload: data, cancellationToken: cancellationToken)", filePreview);
        var adapter = Method(operations, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("CancellationToken cancellationToken = default)", adapter);
        Assert.Contains("AudioConversionOperation.Execute(request, cancellationToken)", adapter);
        Assert.DoesNotContain("CancellationToken.None", adapter);
        Assert.DoesNotContain("new CancellationTokenSource", adapter);

        var cli = ReadSource("CLI/AudioCommand.cs");
        var execute = Method(cli, "internal static int Execute(");
        Assert.Contains("CancellationToken cancellationToken = default", execute);
        ContainsCode(execute,
            "new AudioCommandConversionRequest( file, outputStems[index], output, sampleRate, midiOptions)");
        ContainsCode(execute,
            "new AudioCommandConversionOperation(static (request, token) => ConvertFile( request.InputPath, ConversionExtension(request.InputPath), request.OutputStem, request.OutputDirectory, request.SampleRate, request.MidiOptions, token))");
        Assert.Contains("operation.ExecuteAsync(batch, cancellationToken)", execute);
        var batchAdapter = ReadSource("CLI/AudioCommandConversionOperation.cs");
        Assert.Contains("_convert(request, cancellationToken)", batchAdapter);
        Assert.DoesNotContain("CancellationToken.None", batchAdapter);
        Assert.DoesNotContain("new CancellationTokenSource", batchAdapter);
        var convert = Method(cli, "private static AudioConvertResult ConvertFile(");
        Assert.Contains("MidiRenderOptions midiOptions,\n        CancellationToken cancellationToken)", convert);
        var renamedSeq = Between(convert, "if (extension == \".seq\")", "var data = File.ReadAllBytes(file)");
        ContainsCode(renamedSeq, "ConvertResolved(file, \"SEQ\", outputStem, outputDirectory, sampleRate, midiOptions, cancellationToken: cancellationToken)");
        Assert.DoesNotContain("payload:", renamedSeq);
        Assert.Contains("\".seq\" => \"SEQ\"", cli);
        var cliAdapter = Method(cli, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("AudioConversionOperation.Execute(request, cancellationToken)", cliAdapter);
        var operation = ReadSource("Core/Formats/Audio/AudioConversionOperation.cs");
        Assert.Contains("SeqExtractor.ConvertToWav(path, output, stem, cancellationToken)",
            Method(operation, "private static AudioConvertResult? ConvertPhysical("));
        Assert.Contains("SeqExtractor.ConvertToWav(request.Source, data, stem, output, cancellationToken)",
            Method(operation, "private static AudioConvertResult ConvertPayload("));
        Assert.DoesNotContain("CancellationToken.None", operation);
    }

    [Fact]
    public void ForeignSeqPreview_ReportsSkippedContentBeforeGenericFailureOrExistingOutputLookup()
    {
        var preview = Method(ReadApp("AudioConverterTabOperations.cs"), "private static string? ConvertFilePreview(");
        const string skippedGate = "parent.AudioFormat == \"SEQ\" && result is { Skipped: true }";
        AssertBefore(preview, "ConvertResolved(parent, tempDir, stem, payload: data, cancellationToken: cancellationToken)", skippedGate);
        AssertBefore(preview, skippedGate, "throw new NotSupportedException(");
        Assert.Contains("result.ErrorMessage ?? \"Not a PSY-Q SEQ (pQES) song\"", preview);
        AssertBefore(preview, "throw new NotSupportedException(", "if (result is not { Success: true })");
        AssertBefore(preview, "if (result is not { Success: true })", "File.Exists(wavPath)");

        var skip = Between(preview, skippedGate, "if (result is not { Success: true })");
        Assert.DoesNotContain("return null", skip);
        Assert.DoesNotContain("File.Exists", skip);
        Assert.DoesNotContain("No same-stem", skip);
    }

    [Fact]
    public void RecognizedSeqPreview_PreservesRenderFailureBeforeGenericNullOrOutputLookup()
    {
        var preview = Between(
            Method(ReadApp("AudioConverterTabOperations.cs"), "private static string? ConvertFilePreview("),
            "var result = parent.AudioFormat", "var channelPath =");
        const string failureGate = "parent.AudioFormat == \"SEQ\" && result is { Success: false }";
        AssertBefore(preview, "throw new NotSupportedException(", failureGate);
        AssertBefore(preview, failureGate, "throw new InvalidDataException(");
        AssertBefore(preview, "throw new InvalidDataException(", "if (result is not { Success: true })");
        AssertBefore(preview, "if (result is not { Success: true })", "File.Exists(wavPath)");
        var failure = Between(preview, failureGate, "if (result is not { Success: true })");
        Assert.Contains("result.ErrorMessage ?? \"Failed to render PSY-Q SEQ song\"", failure);
        Assert.DoesNotContain("return null", failure);
        Assert.DoesNotContain("File.Exists", failure);

        var loading = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async Task RunAudioPreviewAsync(");
        var ordinaryFailure = Between(loading, "catch (OperationCanceledException)", "finally");
        AssertBefore(ordinaryFailure, "catch (Exception error)", "if (IsCurrentPreview(item, cts, token))");
        AssertBefore(ordinaryFailure, "if (IsCurrentPreview(item, cts, token))",
            "LiveText.Bind(PreviewErrorText, TextBlock.TextProperty, \"Audio.PreviewFailed\", error.Message)");
        Assert.Contains("PreviewErrorText.Visibility = Visibility.Visible", ordinaryFailure);
        Assert.DoesNotContain("_media.ReplaceAsync", ordinaryFailure);
        Assert.DoesNotContain("_previewCache[", ordinaryFailure);
    }

    [Fact]
    public void UnsupportedPreview_PreservesItsDiagnosticThroughCurrentSelectionGuardWithoutPlaying()
    {
        // NativeMediaSession now owns preparation/adoption. Unsupported SEQ content must still throw
        // its specific message before publication, and the tab displays it only for the current request.
        var file = Method(ReadApp("AudioConverterTabOperations.cs"), "private static string? ConvertFilePreview(");
        AssertBefore(file, "parent.AudioFormat == \"SEQ\" && result is { Skipped: true }", "throw new NotSupportedException(");
        AssertBefore(file, "throw new NotSupportedException(", "File.Exists(wavPath)");
        Assert.Contains("result.ErrorMessage ?? \"Not a PSY-Q SEQ (pQES) song\"", file);
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var input = Method(tab, "private async Task<PreparedMediaInput> PreparePlaybackInputAsync(");
        AssertBefore(input, "AudioConverterTabOperations.ConvertForPreview(", "_previewCache[cacheKey] = cached");
        var inputFailure = input[input.IndexOf("catch (Exception error)", StringComparison.Ordinal)..];
        Assert.Contains("throw;", inputFailure);
        Assert.DoesNotContain("_previewCache[", inputFailure);
        Assert.DoesNotContain("WindowsFirstMediaInput.CreateAsync", inputFailure);
        var preview = Method(tab, "private async Task RunAudioPreviewAsync(");
        var unsupported = Between(preview, "catch (OperationCanceledException)", "finally");
        AssertBefore(unsupported, "catch (OperationCanceledException)", "catch (Exception error)");
        foreach (var mutation in new[]
                 {
                     "PreviewLoading.IsActive = false", "AudioIcon.Visibility = Visibility.Visible",
                     "LiveText.Bind(PreviewErrorText", "PreviewErrorText.Visibility = Visibility.Visible",
                 })
        {
            AssertBefore(unsupported, "if (IsCurrentPreview(item, cts, token))", mutation);
        }
        Assert.Contains("\"Audio.PreviewFailed\", error.Message", unsupported);
        Assert.DoesNotContain("_media.ReplaceAsync", unsupported);
        Assert.DoesNotContain("_previewCache[", unsupported);
        Assert.DoesNotContain("Failed to decode audio", unsupported);
        var owned = Method(ReadShared("Slfx77.Multitool.Core/Playback/OwnedPreparation.cs"),
            "private async Task CompleteAsync(");
        AssertBefore(owned, "result = await prepare(work.Token)", "adopt(result)");
        var retainedFailure = Between(owned, "catch (Exception ex)", "finally");
        Assert.Contains("ReferenceEquals(_current, work)) failure = ex", retainedFailure);
        Assert.DoesNotContain("adopt(", retainedFailure);
        Assert.Contains("completion.TrySetException(failure)", owned);
    }

    [Fact]
    public void PreviewReplacement_StopsThePreviousPlayerAndGuardsSuccessfulPublication()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var preview = Method(tab, "private Task LoadAudioPreview(");
        AssertBefore(preview, "CancelPreviewRequest()", "CancellationTokenSource.CreateLinkedTokenSource(");
        AssertBefore(preview, "StopPlayback()", "RunAudioPreviewAsync(");
        Assert.Contains("_scanCts?.Token ?? new CancellationToken(true)", preview);
        var run = Method(tab, "private async Task RunAudioPreviewAsync(");
        AssertBefore(run, "await previous", "if (IsCurrentPreview(item, cts, token))");
        AssertBefore(run, "if (IsCurrentPreview(item, cts, token))", "await PrepareAudioPreviewAsync(");
        var prepare = Method(tab, "private async Task PrepareAudioPreviewAsync(");
        AssertBefore(prepare, "await _playbackRetirement", "token.ThrowIfCancellationRequested()");
        AssertBefore(prepare, "PreviewErrorText.Visibility = Visibility.Collapsed", "await _media.ReplaceAsync(");
        Assert.Contains("AudioPlayer.IsPresentationActive && autoplayVersion == AudioPlayer.PresentationVersion", prepare);
        var input = Method(tab, "private async Task<PreparedMediaInput> PreparePlaybackInputAsync(");
        var converted = Between(input, "cached = await Task.Run(", "preparedPath = cached");
        AssertBefore(converted, "cancellationToken.ThrowIfCancellationRequested()", "_previewCache[cacheKey] = cached");
        AssertBefore(converted, "if (cached is null)", "_previewCache[cacheKey] = cached");
        var session = Method(ReadShared("Slfx77.Multitool.WinUI/Playback/NativeMediaSession.cs"),
            "private async Task<bool> ReplaceCoreAsync(");
        AssertBefore(session, "await retirement", "_preparation.RunAsync(");
        AssertBefore(session, "_disposed || version != _version || cancellationToken.IsCancellationRequested", "_preparation.RunAsync(");
        ContainsCode(session, "Activate(input, autoPlay && wasActive && _preview.IsPresentationActive && presentationVersion == _preview.PresentationVersion,");
        var owned = Method(ReadShared("Slfx77.Multitool.Core/Playback/OwnedPreparation.cs"),
            "private async Task CompleteAsync(");
        AssertBefore(owned, "!_disposed && !work.IsCancellationRequested && ReferenceEquals(_current, work)", "adopt(result)");
    }

    [Fact]
    public void ClearPreview_StopsAndCancelsWorkThenResetsVisibleStateWithDisabledTransport()
    {
        var clear = Method(ReadApp("AudioConverterTab.xaml.cs"), "private void ClearPreview()");
        AssertBefore(clear, "StopPlayback()", "CancelPreviewRequest()");
        foreach (var reset in new[]
                 {
                     "PreviewPlaceholderText.Visibility = Visibility.Visible",
                     "PreviewLoading.IsActive = false", "AudioIcon.Visibility = Visibility.Visible",
                     "PreviewFileNameText.Text = \"\"", "PreviewInfoText.Text = \"\"",
                     "PreviewErrorText.Visibility = Visibility.Collapsed",
                 })
        {
            AssertBefore(clear, "CancelPreviewRequest()", reset);
        }

        Assert.DoesNotContain("StartPlayback", clear);
        Assert.DoesNotContain("IsEnabled = true", clear);

        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var cancel = Method(tab, "private void CancelPreviewRequest()");
        AssertBefore(cancel, "_previewCts = null", "cancellation.Cancel()");
        AssertBefore(cancel, "if (_previewTask.IsCompleted)", "cancellation.Dispose()");
        var run = Method(tab, "private async Task RunAudioPreviewAsync(");
        var finalizer = run[run.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertBefore(finalizer, "if (!ReferenceEquals(_previewCts, cts))", "cts.Dispose()");
        var stop = Method(tab, "private void StopPlayback()");
        Assert.Contains("_playbackRetirement = _media.ClearAsync().AsTask()", stop);
        var native = ReadShared("Slfx77.Multitool.WinUI/Playback/NativeMediaSession.cs");
        var sharedClear = Method(native, "public ValueTask ClearAsync()");
        AssertBefore(sharedClear, "_version++", "_preparation.Cancel()");
        AssertBefore(sharedClear, "TrackRetirement()", "DrainRetirementsAsync()");
        Assert.Contains("RetireCurrentAsync(false)", Method(native, "private void TrackRetirement()"));
        Assert.Contains("Player = null", Method(native, "private Task RetireCurrentAsync("));
        Assert.Contains("_preview.DetachPlayer(player)", Method(native, "private async Task RetireNativePlayerAsync("));
        var control = ReadShared("Slfx77.Multitool.WinUI/Playback/NativeMediaPreview.cs");
        Assert.Contains("if (ReferenceEquals(_player, expected)) SetPlayer(null)",
            Method(control, "internal void DetachPlayer("));
        Assert.Contains("NativeElement.TransportControls.IsEnabled = player is not null",
            Method(control, "internal void SetPlayer("));
        var resetSource = Method(tab, "private async Task ResetSourceAsync()");
        AssertBefore(resetSource, "ClearPreview()", "_parentFiles.Clear()");
        var load = Method(tab, "private async Task LoadSourceAsync(");
        AssertBefore(load, "await ResetExploreAsync()", "_scanTask = RunAudioScanAsync(");
    }

    private static void ContainsCode(string source, string expected)
    {
        Assert.Contains(System.Text.RegularExpressions.Regex.Replace(expected, @"\s+", " "),
            System.Text.RegularExpressions.Regex.Replace(source, @"\s+", " "));
    }

    private static string ReadShared(string relativePath) =>
        ReadSource("../../shared/Multitool.Shared/src/" + relativePath);

    private static void AssertBefore(string source, string first, string second)
    {
        var a = source.IndexOf(first, StringComparison.Ordinal);
        var b = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"Expected '{first}' before '{second}'.");
    }

    private static string Method(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method declaration: {declaration}");
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing method end: {declaration}");
        return source[start..end];
    }

    private static string Between(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing section start: {first}");
        var end = source.IndexOf(second, start + first.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing section end: {second}");
        return source[start..end];
    }

    private static string ReadApp(string relativePath)
    {
        return ReadSource("App/Tabs/" + relativePath);
    }

    private static string ReadSource(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                continue;
            }

            return File.ReadAllText(Path.Combine(directory.FullName, "src", "NeversoftMultitool", relativePath))
                .Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }
}

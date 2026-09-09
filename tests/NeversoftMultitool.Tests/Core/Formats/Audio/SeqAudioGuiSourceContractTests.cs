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

        var folder = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async void InputBrowse_Click(");
        AssertBefore(folder, "FindAudioFiles(", "FormatProbe.ProbeAudio(filePath)");
        var probeDecision = Between(folder, "var probe = FormatProbe.ProbeAudio(filePath);",
            "if (unsupported.Count > 0)");
        Assert.Contains("probe.Support == FormatProbe.FormatSupport.Unsupported", probeDecision);
        Assert.Contains("unsupported.Add(", probeDecision);
        Assert.Contains("probe.UnsupportedReason", probeDecision);
        Assert.Contains("supported.Add(filePath)", probeDecision);
        Assert.Contains("ScanSummaryDialog.ShowIfNeeded(", folder);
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
        var adapter = Between(ReadApp("AudioConverterTabOperations.cs"),
            "private static AudioConvertResult ConvertSeqSong(",
            "private static AudioConvertResult ConvertVabBank(");
        Assert.Contains("SeqExtractor.ConvertToWav(entry.Source, data, outputStem, outputDir, cancellationToken)",
            adapter);
        Assert.DoesNotContain("TryReadCompanion", adapter);
        Assert.DoesNotContain("File.ReadAllBytes", adapter);
        Assert.DoesNotContain("FileSystemAssetSource", adapter);
        Assert.DoesNotContain("VabProgramSet.Parse", adapter);
        Assert.DoesNotContain("SeqSynthesizer.Render", adapter);
        Assert.DoesNotContain("WavWriter", adapter);
    }

    [Fact]
    public void BatchAndPreview_KeepMobileHandheldStandardDispatchBeforePsyQSeq()
    {
        var operations = ReadApp("AudioConverterTabOperations.cs");
        foreach (var declaration in new[]
                 {
                     "public static AudioConvertResult ConvertFile(",
                     "private static string? ConvertFilePreview("
                 })
        {
            var dispatch = Method(operations, declaration);
            AssertBefore(dispatch, "MobileAudioFormatSupport.ConvertToWav(",
                "HandheldAudioFormatSupport.ConvertToWav(");
            AssertBefore(dispatch, "HandheldAudioFormatSupport.ConvertToWav(",
                "StandardAudioFormatSupport.ConvertToWav(");
            AssertBefore(dispatch, "StandardAudioFormatSupport.ConvertToWav(", "\"SEQ\" => ConvertSeqSong(");
        }

        Assert.Contains("\"SEQ\" => ConvertSeqSong(entry, data, outputStem, outputDir, cancellationToken)",
            Method(operations, "public static AudioConvertResult ConvertFile("));
        Assert.Contains("\"SEQ\" => ConvertSeqSong(parent, data, stem, tempDir, cancellationToken)",
            Method(operations, "private static string? ConvertFilePreview("));
    }

    [Fact]
    public void GuiAndCliSeqConversion_PropagateCallerTokensToEverySeqEntryPoint()
    {
        var operations = ReadApp("AudioConverterTabOperations.cs");
        var guiBatch = Method(operations, "public static AudioConvertResult ConvertFile(");
        Assert.Contains("CancellationToken cancellationToken = default", guiBatch);
        Assert.Contains("ConvertSeqSong(entry, data, outputStem, outputDir, cancellationToken)", guiBatch);
        var guiPreview = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("CancellationToken cancellationToken = default", guiPreview);
        Assert.Contains("ConvertFilePreview(parent, conversionDir, cancellationToken, midiOptions)", guiPreview);
        var filePreview = Method(operations, "private static string? ConvertFilePreview(");
        Assert.Contains("CancellationToken cancellationToken,\n        MidiRenderOptions? midiOptions = null)",
            filePreview);
        Assert.Contains("ConvertSeqSong(parent, data, stem, tempDir, cancellationToken)", filePreview);
        var adapter = Method(operations, "private static AudioConvertResult ConvertSeqSong(");
        Assert.Contains("CancellationToken cancellationToken)", adapter);
        Assert.Contains("SeqExtractor.ConvertToWav(entry.Source, data, outputStem, outputDir, cancellationToken)",
            adapter);
        Assert.DoesNotContain("CancellationToken.None", adapter);
        Assert.DoesNotContain("new CancellationTokenSource", adapter);

        var cli = ReadSource("CLI/AudioCommand.cs");
        var execute = Method(cli, "internal static int Execute(");
        Assert.Contains("CancellationToken cancellationToken = default", execute);
        Assert.Contains(
            "outputStems[fileIndex],\n                output,\n                sampleRate,\n                cancellationToken: cancellationToken,\n                midiOptions: midiOptions)",
            execute);
        var convert = Method(cli, "private static AudioConvertResult ConvertFile(");
        Assert.Contains("MidiRenderOptions midiOptions,\n        CancellationToken cancellationToken)", convert);
        Assert.Contains(
            "\".seq\" => SeqExtractor.ConvertToWav(file, outputDirectory, cancellationToken: cancellationToken)",
            convert);
        Assert.Contains("SeqExtractor.ConvertToWav(file, outputDirectory, outputStem, cancellationToken)", convert);
        Assert.DoesNotContain("SeqExtractor.ConvertToWav(file, outputDirectory)", convert);
        Assert.DoesNotContain("SeqExtractor.ConvertToWav(file, outputDirectory, outputStem)", convert);
    }

    [Fact]
    public void ForeignSeqPreview_ReportsSkippedContentBeforeGenericFailureOrExistingOutputLookup()
    {
        var preview = Method(ReadApp("AudioConverterTabOperations.cs"), "private static string? ConvertFilePreview(");
        const string skippedGate = "parent.AudioFormat == \"SEQ\" && result is { Skipped: true }";
        AssertBefore(preview, "\"SEQ\" => ConvertSeqSong(parent, data, stem, tempDir, cancellationToken)", skippedGate);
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
            "var result = MobileAudioFormatSupport.ConvertToWav(", "var channelPath =");
        const string failureGate = "parent.AudioFormat == \"SEQ\" && result is { Success: false }";
        AssertBefore(preview, "throw new NotSupportedException(", failureGate);
        AssertBefore(preview, failureGate, "throw new InvalidDataException(");
        AssertBefore(preview, "throw new InvalidDataException(", "if (result is not { Success: true })");
        AssertBefore(preview, "if (result is not { Success: true })", "File.Exists(wavPath)");
        var failure = Between(preview, failureGate, "if (result is not { Success: true })");
        Assert.Contains("result.ErrorMessage ?? \"Failed to render PSY-Q SEQ song\"", failure);
        Assert.DoesNotContain("return null", failure);
        Assert.DoesNotContain("File.Exists", failure);

        var loading = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async Task LoadAudioPreview(");
        // The same guard appears inside the exception handler with sixteen spaces of indentation
        // and after the handler with twelve spaces. Indentation distinguishes the two guards.
        var ordinaryFailure = Between(loading, "catch (Exception ex)",
            "\n            if (!IsCurrentPreview(item, cts, token))");
        AssertBefore(ordinaryFailure, "if (!IsCurrentPreview(item, cts, token))",
            "PreviewErrorText.Text = $\"Preview error: {ex.Message}\"");
        Assert.Contains("PreviewErrorText.Visibility = Visibility.Visible", ordinaryFailure);
        Assert.DoesNotContain("StartPlayback", ordinaryFailure);
        Assert.DoesNotContain("_previewCache[", ordinaryFailure);
    }

    [Fact]
    public void UnsupportedPreview_HasItsOwnCurrentSelectionGuardAndNonplayingVisibleDiagnostic()
    {
        var preview = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async Task LoadAudioPreview(");
        AssertBefore(preview, "catch (OperationCanceledException)", "catch (NotSupportedException ex)");
        AssertBefore(preview, "catch (NotSupportedException ex)", "catch (Exception ex)");
        var unsupported = Between(preview, "catch (NotSupportedException ex)", "catch (Exception ex)");
        foreach (var mutation in new[]
                 {
                     "PreviewLoading.IsActive = false", "AudioIcon.Visibility = Visibility.Visible",
                     "PreviewErrorText.Text", "PreviewErrorText.Visibility = Visibility.Visible",
                     "PlayPauseButton.IsEnabled = false", "StopButton.IsEnabled = false"
                 })
        {
            AssertBefore(unsupported, "if (!IsCurrentPreview(item, cts, token))", mutation);
        }

        Assert.Contains("PreviewErrorText.Text = $\"Unsupported preview: {ex.Message}\"", unsupported);
        Assert.Contains("return;", unsupported);
        Assert.DoesNotContain("StartPlayback", unsupported);
        Assert.DoesNotContain("_previewCache[", unsupported);
        Assert.DoesNotContain("PlayPauseButton.IsEnabled = true", unsupported);
        Assert.DoesNotContain("Failed to decode audio", unsupported);

        var ordinaryFailure = preview[preview.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
        Assert.Contains("PreviewErrorText.Text = $\"Preview error: {ex.Message}\"", ordinaryFailure);
    }

    [Fact]
    public void PreviewReplacement_StopsThePreviousPlayerAndGuardsSuccessfulPublication()
    {
        var preview = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async Task LoadAudioPreview(");
        AssertBefore(preview, "previousPreviewCts.CancelAsync()", "var cts = new CancellationTokenSource()");
        AssertBefore(preview, "StopPlayback()", "await Task.Run(");
        AssertBefore(preview, "PreviewErrorText.Visibility = Visibility.Collapsed", "await Task.Run(");
        AssertBefore(preview, "PlayPauseButton.IsEnabled = false", "await Task.Run(");
        AssertBefore(preview, "StopButton.IsEnabled = false", "await Task.Run(");
        var afterFailure = preview[preview.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
        AssertBefore(afterFailure, "if (!IsCurrentPreview(item, cts, token))", "if (wavPath != null)");
        AssertBefore(afterFailure, "if (wavPath != null)", "_previewCache[cacheKey] = wavPath;");
        var afterCache =
            afterFailure[afterFailure.IndexOf("_previewCache[cacheKey] = wavPath;", StringComparison.Ordinal)..];
        AssertBefore(afterCache, "if (!IsCurrentPreview(item, cts, token))", "StartPlayback(wavPath)");
    }

    [Fact]
    public void ClearPreview_StopsAndCancelsWorkThenResetsVisibleStateWithDisabledTransport()
    {
        var clear = Method(ReadApp("AudioConverterTab.xaml.cs"), "private void ClearPreview()");
        AssertBefore(clear, "StopPlayback()", "_previewCts?.Cancel()");
        AssertBefore(clear, "_previewCts?.Cancel()", "_previewCts?.Dispose()");
        AssertBefore(clear, "_previewCts?.Dispose()", "_previewCts = null");
        foreach (var reset in new[]
                 {
                     "PreviewPlaceholderText.Visibility = Visibility.Visible",
                     "PreviewLoading.IsActive = false", "AudioIcon.Visibility = Visibility.Visible",
                     "PlayPauseButton.IsEnabled = false", "StopButton.IsEnabled = false",
                     "PreviewFileNameText.Text = \"\"", "PreviewInfoText.Text = \"\"",
                     "PreviewErrorText.Visibility = Visibility.Collapsed",
                     "CurrentTimeText.Text = \"00:00\"", "TotalTimeText.Text = \"00:00\"",
                     "PlaybackSlider.Value = 0"
                 })
        {
            AssertBefore(clear, "_previewCts = null", reset);
        }

        Assert.DoesNotContain("StartPlayback", clear);
        Assert.DoesNotContain("IsEnabled = true", clear);

        var beginScan = Method(ReadApp("AudioConverterTabN64.cs"), "private CancellationToken BeginAudioScan()");
        AssertBefore(beginScan, "ClearPreview()", "_items.Clear()");
        var archiveScan = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async void SelectArchive_Click(");
        AssertBefore(archiveScan, "var token = BeginAudioScan();", "await Task.Run(");
    }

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

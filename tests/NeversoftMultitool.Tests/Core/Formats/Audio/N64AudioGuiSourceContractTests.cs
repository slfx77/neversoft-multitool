namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Source-level pins on the Windows GUI adapter, which is excluded from the
///     portable test target. These are wiring checks, not executed WinUI/MediaPlayer
///     tests; the catalog/session behavior has separate executable coverage.
/// </summary>
public sealed class N64AudioGuiSourceContractTests
{
    [Fact]
    public void RomCandidates_AreFullZ64ImagesWithoutPretendingEveryCandidateIsAudited()
    {
        var n64 = ReadApp("AudioConverterTabN64Operations.cs");
        var candidate = Between(n64, "internal static bool IsN64RomCandidate(",
            "private static N64RomAudioSession RequireN64Session(");
        Assert.Contains("Path.GetExtension(path).Equals(\".z64\", StringComparison.OrdinalIgnoreCase)", candidate);
        Assert.DoesNotContain(".n64", candidate);
        Assert.DoesNotContain(".v64", candidate);
        Assert.DoesNotContain("ReadBytes", candidate);
        Assert.DoesNotContain("ReadAllBytes", candidate);
        Assert.DoesNotContain("N64RomAudioCatalog.Open", candidate);

        var operations = ReadApp("AudioConverterTabOperations.cs");
        var detection = Method(operations, "public static bool IsAudioFile(string path, byte[]? data)");
        AssertBefore(detection, "if (IsN64RomCandidate(path))", "ZodiacSoundBank");
        Assert.Contains("\".z64\" => \"N64 ROM\"", Method(operations, "public static string DetectFormat("));
    }

    [Fact]
    public void ChildCatalog_RetainsUnavailableRowsAndExactCoreSelections()
    {
        var enumerate = Method(ReadApp("AudioConverterTabN64Operations.cs"),
            "private static List<AudioSampleEntry> EnumerateN64Children(");
        Assert.Contains("RequireN64Session(parent).Enumerate(cancellationToken).Select(", enumerate);
        Assert.DoesNotContain(".Where(", enumerate);
        Assert.Contains("N64Entry = entry", enumerate);
        Assert.Contains("SampleIndex = entry.Id.Index", enumerate);
        Assert.Contains("SampleName = entry.Name", enumerate);
        Assert.Contains("SampleRate = entry.SampleRateHz", enumerate);
        Assert.Contains("DurationSeconds = entry.DurationSeconds", enumerate);
        Assert.DoesNotContain("ReadBytes", enumerate);
        Assert.DoesNotContain("N64RomAudioCatalog.Open", enumerate);

        var parent = ReadApp("Models/AudioFileEntry.cs");
        Assert.Contains("N64RomAudioSession? N64Session", parent);
        Assert.Contains("or \"N64 ROM\"", parent);
    }

    [Fact]
    public void ChildDisplay_UsesFullCueSourceAndExplicitUnavailableReason()
    {
        var sample = ReadApp("Models/AudioSampleEntry.cs");
        Assert.Contains("public bool IsPlayable => N64Entry?.IsPlayable ?? true;", sample);
        Assert.Contains("public string? UnavailableReason => N64Entry?.UnavailableReason;", sample);
        Assert.Contains("n64.Id.CueSource is { } cueSource", sample);
        Assert.Contains("{cueSource}: cue #{n64.Id.Index:D4}", sample);
        Assert.Contains("Effect #{n64.Id.Index:D4}", sample);
        Assert.Contains("N64Entry is { IsPlayable: false } n64", sample);
        Assert.Contains("{n64.Status}: {n64.UnavailableReason}", sample);
        Assert.DoesNotContain("Path.GetFileName(cueSource)", sample);
        Assert.DoesNotContain("IsPlayable => !", sample);
    }

    [Fact]
    public void Preview_RejectsUnavailableRowsBeforeRenderingAndUsesUniqueSafeCorePaths()
    {
        var preview = Method(ReadApp("AudioConverterTabN64Operations.cs"),
            "private static string? ConvertN64Preview(");
        AssertBefore(preview, "if (sample.N64Entry is not { IsPlayable: true } entry)",
            "RequireN64Session(sample.Parent).Render(entry.Id, cancellationToken)");
        AssertBefore(preview, "cancellationToken.ThrowIfCancellationRequested();", "Guid.NewGuid()");
        Assert.Contains("N64AudioOutput.ResolveOutputPath(directory, entry.OutputRelativePath)", preview);
        Assert.Contains(
            "N64AudioOutput.WriteRender(result, output, ProtectedN64Sources(sample.Parent.Source), cancellationToken)",
            preview);
        Assert.DoesNotContain("sample.SampleIndex", preview);
        Assert.DoesNotContain("vabSampleRate", preview);
        Assert.DoesNotContain("WavWriter", preview);

        var operations = ReadApp("AudioConverterTabOperations.cs");
        var dispatch = Method(operations, "public static string? ConvertForPreview(");
        AssertBefore(dispatch, "ConvertN64Preview(n64Sample, tempDir, cancellationToken)",
            "Directory.CreateDirectory(");
        Assert.Contains("if (item is AudioFileEntry { AudioFormat: \"N64 ROM\" })", dispatch);
    }

    [Fact]
    public void Export_PreservesParentAndPerEntryNamespacesAndSourceProtection()
    {
        var n64 = ReadApp("AudioConverterTabN64Operations.cs");
        var export = Between(n64, "private static AudioConvertResult ConvertN64Rom(",
            "private static string? ConvertN64Preview(");
        Assert.Contains("N64AudioOutput.ExportAll(RequireN64Session(parent), Path.Combine(outputDirectory, outputStem)",
            export);
        Assert.Contains("ProtectedN64Sources(parent.Source), cancellationToken", export);
        Assert.Contains("ArchiveAssetSource archive => [archive.Backend.ArchivePath]", n64);
        Assert.Contains("_ => [source.FileSystemPath]", n64);

        var output = ReadSource("CLI/N64AudioOutput.cs");
        var batch = Method(output, "internal static AudioConvertResult ExportAll(");
        Assert.Contains("ResolveOutputPath(outputDirectory, entry.OutputRelativePath)", batch);
        Assert.Contains("if (!entry.IsPlayable)", batch);
        Assert.Contains("session.Render(entry.Id, cancellationToken)", batch);
        Assert.Contains("Entries = entries", batch);
        Assert.Contains("UnavailableEntries = unavailable", batch);
        Assert.Contains("\"catalog.json\"", batch);
        AssertBefore(batch, "sources.RejectAliases(reportPath)", "var written = 0");
        AssertBefore(batch, "sources.RejectAliases(destinations[index])", "var written = 0");
        Assert.Contains("SourceSafeOutputFile.WriteTransactionally", batch);
    }

    [Fact]
    public void SessionAdapter_KeepsLifetimeCancellationThroughRenderAndFinalReturn()
    {
        var source = ReadSource("Core/Formats/Audio/N64RomAudioSession.cs");
        var render = Method(source, "internal N64RomAudioRenderResult Render(");
        AssertBefore(render, "using var linked = Link(cancellationToken)", ".Render(id, linked.Token)");
        AssertBefore(render, ".Render(id, linked.Token)", "linked.Token.ThrowIfCancellationRequested()");
        AssertBefore(render, "linked.Token.ThrowIfCancellationRequested()", "return rendered;");
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token)", source);
        Assert.DoesNotContain("using NeversoftMultitool.CLI", source);
    }

    [Fact]
    public void GuiScan_RoutesDirectRomsBeforeArchiveTraversalAndKeepsFullSourceParents()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var picker = Method(tab, "internal async Task LoadExploreArchiveAsync(");
        AssertBefore(picker, "var token = BeginAudioScan();", "IsN64RomCandidate(path)");
        AssertBefore(picker, "IsN64RomCandidate(path)", "ArchiveAssetBackend.TryOpen(path)");
        var direct = Between(picker, "if (AudioConverterTabOperations.IsN64RomCandidate(path))", "await Task.Run(");
        Assert.Contains("new FileSystemAssetSource(path)", direct);
        Assert.Contains("return;", direct);
        Assert.DoesNotContain("TryCarve", direct);
        var folder = Method(tab, "internal async Task LoadExploreFolderAsync(");
        AssertBefore(folder, "IsN64RomCandidate(filePath)", "FormatProbe.ProbeAudio(filePath)");
        var romCandidate = Between(folder, "if (AudioConverterTabOperations.IsN64RomCandidate(filePath))",
            "if (AudioConverterTabOperations.IsSfxCueSheet(filePath))");
        Assert.Contains("supported.Add(filePath)", romCandidate);
        Assert.Contains("continue;", romCandidate);
        Assert.Contains("new N64RomAudioSession(asset.Source)",
            Method(tab, "private static AudioScanResult BuildAudioScan("));
        Assert.Contains("or \"N64 ROM\"", Method(tab, "private void StartAudioMetadataProbe()"));

        var publication = picker[picker.IndexOf("scan = BuildAudioScan(assets, token);", StringComparison.Ordinal)..];
        AssertBefore(publication, "if (token.IsCancellationRequested || _disposed)", "_parentFiles.Add(entry)");
        AssertBefore(publication, "pendingPublication.Dispose()", "_parentFiles.Add(entry)");
        AssertBefore(publication, "if (!pendingPublication.TryPublish())", "_parentFiles.Add(entry)");
        Assert.Contains("entry.N64Session?.Dispose()", Method(tab, "private static void DiscardUnpublishedAudioScan("));
    }

    [Fact]
    public void ScanReplacementAndDispose_ReleaseOldSessionsBeforeDiscardingTheirRows()
    {
        var helpers = ReadApp("AudioConverterTabN64.cs");
        var begin = Method(helpers, "private CancellationToken BeginAudioScan()");
        AssertBefore(begin, "_scanCts.Cancel();", "_scanCts = new CancellationTokenSource()");
        AssertBefore(begin, "_conversionController.CancelCurrent()", "ReleaseN64Sessions()");
        AssertBefore(begin, "ClearPreview()", "ReleaseN64Sessions()");
        AssertBefore(begin, "ReleaseN64Sessions()", "_parentFiles.Clear()");
        Assert.Contains("_previewCache.Clear()", begin);
        Assert.Contains("_childLoads.Clear()", begin);
        Assert.Contains("_expandRequestVersion++", begin);
        var release = Method(helpers, "private void ReleaseN64Sessions()");
        Assert.Contains("foreach (var parent in _parentFiles)", release);
        Assert.Contains("parent.N64Session?.Dispose()", release);
        Assert.Contains("parent.CachedChildren = null", release);

        var dispose = Method(ReadApp("AudioConverterTab.xaml.cs"), "public void Dispose()");
        AssertBefore(dispose, "_disposed = true", "_scanCts.Cancel()");
        AssertBefore(dispose, "ReleaseN64Sessions()", "_parentFiles.Clear()");
        Assert.Contains("ClearPreview()", dispose);
        Assert.Contains("_conversionController.Dispose()", dispose);
    }

    [Fact]
    public void AsyncExpansion_DeduplicatesLoadsAndHonorsLatestIndividualAndBulkRequests()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var ensure = Method(tab, "private async Task<bool> EnsureChildrenAsync(");
        Assert.Contains("_childLoads.TryGetValue(parent, out var load)", ensure);
        Assert.Contains("Task.Run(() => AudioConverterTabOperations.EnumerateChildren(parent, token), token)", ensure);
        Assert.Contains("_childLoads.Add(parent, load)", ensure);
        AssertBefore(ensure, "var children = await load", "parent.CachedChildren = children");
        var afterLoad = ensure[ensure.IndexOf("var children = await load", StringComparison.Ordinal)..];
        AssertBefore(afterLoad, "token.IsCancellationRequested || _disposed || !_parentFiles.Contains(parent)",
            "parent.CachedChildren = children");
        Assert.Contains("ReferenceEquals(current, load)", ensure);

        var individual = Method(tab, "private async void ExpandCollapse_Click(");
        AssertBefore(individual, "_expandRequestVersion++", "await EnsureChildrenAsync(");
        Assert.Contains("++parent.ExpandRequestVersion", individual);
        AssertBefore(individual, "requestVersion != parent.ExpandRequestVersion", "_items.Insert(");
        var bulk = Method(tab, "private async void ExpandAll_Click(");
        Assert.Contains("var requestVersion = ++_expandRequestVersion", bulk);
        AssertBefore(bulk, "requestVersion != _expandRequestVersion", "_items.Clear()");
        var collapse = Method(tab, "private void CollapseAll_Click(");
        AssertBefore(collapse, "_expandRequestVersion++", "_items.Clear()");
        Assert.Contains("parent.ExpandRequestVersion++", collapse);
    }

    [Fact]
    public void UnavailableAndParentSelections_CancelPreviewAndRemainNonPlaying()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var selection = Method(tab, "private async void FilesListView_SelectionChanged(");
        AssertBefore(selection, "if (!sample.IsPlayable)", "await LoadAudioPreview(sample)");
        AssertBefore(selection, "ShowUnavailableSample(sample)", "await LoadAudioPreview(sample)");
        Assert.Contains("ReferenceEquals(FilesListView.SelectedItem, parent)", selection);
        var parent = Method(tab, "private void ShowParentInfo(");
        // ClearPreview surrenders the shared preview's player, so the parent view cannot remain playing.
        AssertBefore(parent, "ClearPreview()", "PreviewFileNameText.Text");
        var unavailable = Method(ReadApp("AudioConverterTabN64.cs"), "private void ShowUnavailableSample(");
        AssertBefore(unavailable, "ClearPreview()", "PreviewFileNameText.Text");
        Assert.Contains("sample.UnavailableReason", unavailable);
        Assert.Contains("N64AudioOutput.FidelityNotice", unavailable);
        // ClearPreview, asserted first above, is what surrenders the shared preview's player here.
        Assert.DoesNotContain("StartPlayback", unavailable);
    }

    [Fact]
    public void PreviewPublication_RequiresCurrentChildIdentityBeforeCachingAndPlaying()
    {
        var preview = Method(ReadApp("AudioConverterTab.xaml.cs"), "private async Task LoadAudioPreview(");
        Assert.Contains("new AudioPreviewCacheKey(sample, null, vabSampleRate)", preview);
        Assert.DoesNotContain("new AudioPreviewCacheKey(sample.Parent", preview);
        AssertBefore(preview, "if (!sample.IsPlayable)", "_previewCache.TryGetValue");
        ContainsCode(preview, "vabSampleRate, midiOptions), token);");
        AssertBefore(preview, "if (!IsCurrentPreview(item, cts, token))", "if (wavPath != null)");
        AssertBefore(preview, "if (wavPath != null)", "_previewCache[cacheKey] = wavPath;");
        var afterCache = preview[preview.IndexOf("_previewCache[cacheKey] = wavPath;", StringComparison.Ordinal)..];
        AssertBefore(afterCache, "if (!IsCurrentPreview(item, cts, token))", "StartPlayback(wavPath,");
        var current = Between(ReadApp("AudioConverterTabN64.cs"), "private bool IsCurrentPreview(",
            "private void ShowUnavailableSample(");
        Assert.Contains("!_disposed && !token.IsCancellationRequested", current);
        Assert.Contains("ReferenceEquals(_previewCts, cts)", current);
        Assert.Contains("ReferenceEquals(FilesListView.SelectedItem, item)", current);
    }

    [Fact]
    public void RetiredMediaPlayerCallbacks_CannotChangeTheCurrentSelection()
    {
        // The ended and failed callbacks and the position timer moved into the shared preview control, so
        // this tab no longer owns them. Their guard survives as the shared presentation version: a decode
        // that completes after the pane moved on must not begin playing.
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        Assert.DoesNotContain("MediaPlayer_MediaEnded", tab);
        Assert.DoesNotContain("MediaPlayer_MediaFailed", tab);
        Assert.DoesNotContain("_positionTimer", tab);
        var start = Method(tab, "private void StartPlayback(");
        AssertBefore(start, "StopPlayback()", "AudioPlayer.SetPlayer(_mediaPlayer)");
        Assert.Contains(
            "AudioPlayer.IsPresentationActive && autoplayVersion == AudioPlayer.PresentationVersion", start);
        Assert.Contains("AudioPlayer.SetPlayer(null)", Method(tab, "private void StopPlayback("));
    }

    [Fact]
    public void BatchController_PropagatesCancellationAndRetainsIdentityForQueuedTerminalStatus()
    {
        var source = ReadApp("AudioConverterTabConversionController.cs");
        var convert = Method(source, "public async Task ConvertAsync(");
        Assert.Contains("_currentJob = cts", convert);
        Assert.Contains("new AudioOutputStemInput(entry.FileName, entry.RelativePath)", convert);
        ContainsCode(convert, "outputStems[entryIndex], midiOptions, token);");
        Assert.Contains("catch (OperationCanceledException) when (token.IsCancellationRequested)", convert);
        Assert.Contains("if (IsCurrent(cts, token))", convert);
        ContainsCode(convert, "if (!IsCurrent(cts, token)) { return; } entry.SampleCount");
        ContainsCode(convert, "if (!IsCurrent(cts, token)) { return; } entry.Details = ex.Message");
        var terminal = convert[convert.IndexOf("stopwatch.Stop();", StringComparison.Ordinal)..];
        AssertBefore(terminal, "if (!IsCurrent(cts, token))", "conversionProgress.Value = 100");

        var finalizer = convert[convert.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertBefore(finalizer, "if (ReferenceEquals(_cts, cts))", "_cts = null");
        Assert.Contains("cts.Dispose()", finalizer);
        Assert.DoesNotContain("_currentJob = null", finalizer);
        Assert.Contains("ReferenceEquals(_currentJob, cts) && !token.IsCancellationRequested", source);
        var cancel = Method(source, "internal void CancelCurrent()");
        AssertBefore(cancel, "_currentJob = null", "_cts?.Cancel()");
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

    /// <summary>
    ///     Compares source fragments with runs of whitespace collapsed, so an assertion
    ///     about statement or argument ORDER is not broken by reflowing or re-indenting.
    /// </summary>
    private static void ContainsCode(string source, string expected)
    {
        static string Flatten(string text)
        {
            return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        Assert.Contains(Flatten(expected), Flatten(source), StringComparison.Ordinal);
    }

}
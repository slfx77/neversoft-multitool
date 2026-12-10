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
        // The preview consumes the prepared render inside the session's linked lifetime (d16ea7d2).
        AssertBefore(preview, "if (sample.N64Entry is not { IsPlayable: true } entry)",
            "RequireN64Session(sample.Parent).ConsumePreparedRender(entry.Id, (prepared, token) =>");
        AssertBefore(preview, "(prepared, token) =>", "Guid.NewGuid()");
        Assert.Contains("}, cancellationToken);", preview);
        Assert.Contains("N64AudioOutput.ResolveOutputPath(directory, entry.OutputRelativePath)", preview);
        Assert.Contains(
            "N64AudioOutput.WritePreparedRender(prepared, output, ProtectedN64Sources(sample.Parent.Source), token)",
            preview);
        var consume = Method(ReadSource("Core/Formats/Audio/N64RomAudioSession.cs"),
            "internal void ConsumePreparedRender(");
        AssertBefore(consume, "using var linked = Link(cancellationToken)", ".PrepareRender(id, linked.Token)");
        AssertBefore(consume, ".PrepareRender(id, linked.Token)", "linked.Token.ThrowIfCancellationRequested()");
        AssertBefore(consume, "linked.Token.ThrowIfCancellationRequested()", "consume(prepared, linked.Token)");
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
        // Rows stream through the prepared render under the batch job token (d16ea7d2), and the
        // reports are positional source-generated records (040ab011).
        Assert.Contains("session.ConsumePreparedRender(entry.Id, (prepared, token) =>", batch);
        ContainsCode(batch, "SourceSafeOutputFile.WriteTransactionally(destinations[index], sources, write, token), token), jobToken);");
        ContainsCode(batch, "new N64AudioPendingReport(1, \"inProgress\", FidelityNotice, " +
            "catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason, entries, unavailable)");
        ContainsCode(batch, "catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason, " +
            "entries, written, unavailable, failures)");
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
        Assert.Contains("LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true)", tab);
        var load = Method(tab, "private async Task LoadSourceAsync(");
        AssertBefore(load, "await ResetExploreAsync()", "new ExploreSourceLifetime(snapshot)");
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken)", load);
        Assert.Contains("_scanTask = RunAudioScanAsync(", load);
        var archive = Method(tab, "private static AudioScanResult ScanArchive(");
        AssertBefore(archive, "IsN64RomCandidate(path)", "sourceOwner.BorrowArchive(includeCut: false,");
        var direct = Between(archive, "if (AudioConverterTabOperations.IsN64RomCandidate(path)", "var backend =");
        Assert.Contains("new FileSystemAssetSource(path)", direct);
        Assert.Contains("return BuildLooseAudioScan(", direct);
        Assert.Contains("sourceOwner, token)", direct);
        Assert.DoesNotContain("TryCarve", direct);
        var folder = Method(tab, "private static AudioScanResult ScanFolder(");
        AssertBefore(folder, "IsN64RomCandidate(file)", "FormatProbe.ProbeAudio(file)");
        ContainsCode(folder, "if (!AudioConverterTabOperations.IsN64RomCandidate(file) && !AudioConverterTabOperations.IsSfxCueSheet(file) && !GbcThps3WaveAudition.HasCartridgeExtension(file) && !latePlatformMetadata.ContainsKey(file))");
        Assert.Contains("supported.Add(file)", folder);
        var build = Method(tab, "private static AudioScanResult BuildAudioScan(");
        AssertBefore(build, "new N64RomAudioSession(asset.Source)", "sourceOwner.RegisterResource(session)");
        AssertBefore(build, "sourceOwner.RegisterResource(session)", "entries.Add(row)");
        ContainsCode(build, "catch { session.Dispose(); throw; }");
        Assert.Contains("or \"N64 ROM\"", Method(tab, "private void StartAudioMetadataProbe()"));

        var publication = Method(tab, "private async Task RunAudioScanAsync(");
        AssertBefore(publication, "if (!IsCurrent(source) || token.IsCancellationRequested)", "source.CompleteScan()");
        AssertBefore(publication, "source.CompleteScan()", "_parentFiles.Add(entry)");
        var finalizer = publication[publication.LastIndexOf("finally", StringComparison.Ordinal)..];
        var unpublished = finalizer[finalizer.IndexOf("if (!published && ReferenceEquals(_source, source))", StringComparison.Ordinal)..];
        // Unpublished roots queue for Shared's retryable retirement owner (485f5389).
        AssertBefore(unpublished, "if (!published && ReferenceEquals(_source, source))", "_pendingSourceRetirements.Add(source)");
        AssertBefore(unpublished, "_pendingSourceRetirements.Add(source)", "var retirement = _retiredSources.Own(source)!;");
        AssertBefore(unpublished, "var retirement = _retiredSources.Own(source)!;", "_pendingSourceRetirements.Remove(source)");
        AssertBefore(unpublished, "_pendingSourceRetirements.Remove(source)", "await retirement.DisposeAsync()");
        Assert.DoesNotContain("source.DisposeAsync()", unpublished);
    }

    [Fact]
    public void ScanReplacementAndDispose_DrainReadersBeforeReleasingOldSessions()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var reset = Method(tab, "private async Task ResetSourceAsync()");
        AssertBefore(reset, "_source = null", "_conversionController.CancelAndDrainAsync()");
        AssertBefore(reset, "_sourceReady = false", "ClearPreview()");
        AssertBefore(reset, "_parentFiles.Clear()", "await Task.WhenAll(");
        AssertBefore(reset, "await cancellation.CancelAsync()", "await Task.WhenAll(");
        AssertBefore(reset, "_sourceReady = false", "var browserDrain = _browser.ClearAsync()");
        ContainsCode(reset, "await Task.WhenAll(_scanTask, _metadataTask, DrainPreviewJobsAsync(shutdown: false), _playbackRetirement, conversionDrain, browserDrain, Task.WhenAll(_browserActions.ToArray()), Task.WhenAll(_childLoads.Values))");
        AssertBefore(reset, "await Task.WhenAll(", "cancellation?.Dispose()");
        AssertBefore(reset, "await Task.WhenAll(", "_childLoads.Clear()");
        AssertBefore(reset, "await Task.WhenAll(", "_previewCache.Clear()");
        AssertBefore(reset, "await Task.WhenAll(", "await retired.DisposeAsync()");
        AssertBefore(reset, "await retired.DisposeAsync()", "_retiredPreviewOwners.Remove(retired)");
        // Source roots go to Shared's retryable retirement owner only after every reader drained (485f5389).
        AssertBefore(reset, "_retiredPreviewOwners.Remove(retired)", "_retiredSources.Own(pending[index])");
        AssertBefore(reset, "_retiredSources.Own(pending[index])", "await _retiredSources.RetryFailedAsync()");
        Assert.Contains("_expandRequestVersion++", reset);

        var previewDrain = Method(tab, "private async Task DrainPreviewJobsAsync(");
        AssertBefore(previewDrain, "await _previewJobs.CancelAndDrainAsync()", "await _previewJobs.RetryRetainedInputCleanupAsync()");
        Assert.Contains("await _previewJobs.DisposeAsync()", previewDrain);

        var dispose = Method(tab, "private async Task CompleteDisposalAsync(");
        AssertBefore(dispose, "_disposed = true", "await ResetExploreAsync()");
        AssertBefore(dispose, "await ResetExploreAsync()", "await DrainPreviewJobsAsync(shutdown: true)");
        AssertBefore(dispose, "await DrainPreviewJobsAsync(shutdown: true)", "await _browser.DisposeAsync()");
        AssertBefore(dispose, "await ResetExploreAsync()", "await _browser.DisposeAsync()");
        AssertBefore(dispose, "await ResetExploreAsync()", "await _conversionController.DisposeAsync()");
        AssertBefore(dispose, "await ResetExploreAsync()", "AudioPlayer.Dispose()");
        AssertBefore(dispose, "AudioPlayer.Dispose()", "Directory.Delete(_tempDir, true)");
    }

    [Fact]
    public void AsyncExpansion_DeduplicatesLoadsAndHonorsLatestIndividualAndBulkRequests()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var ensure = Method(tab, "private Task<bool> EnsureChildrenAsync(");
        Assert.Contains("_childLoads.TryGetValue(parent, out var load)", ensure);
        Assert.Contains("load = LoadChildrenAsync(parent, token)", ensure);
        Assert.Contains("_childLoads.Add(parent, load)", ensure);
        var load = Method(tab, "private async Task<bool> LoadChildrenAsync(");
        ContainsCode(load, "await Task.Run( () => AudioConverterTabOperations.EnumerateChildren(parent, token), token)");
        AssertBefore(load, "var children = await Task.Run(", "parent.CachedChildren = children");
        AssertBefore(load, "token.IsCancellationRequested || _disposed || !ReferenceEquals(_source, source)",
            "parent.CachedChildren = children");
        AssertBefore(load, "!_parentFiles.Contains(parent)", "parent.CachedChildren = children");
        AssertBefore(load, "var source = _source;", "source.AcquireLease()");
        AssertBefore(load, "source.AcquireLease()", "var children = await Task.Run(");
        AssertBefore(load, "AudioSourceInput.GetRetirement(ex)", "if (ex is OperationCanceledException)");
        AssertBefore(load, "new MediaInputOwner(retirement, sourceLease)",
            "await RetainFailedAudioProbeAsync(ex, inputs)");

        var request = Method(tab, "private void OnBrowserExpansionRequested(");
        AssertBefore(request, "!_disposed && _sourceReady && _parentFiles.Contains(parent)",
            "ObserveBrowserActionAsync(() => ToggleExpansionAsync(parent))");
        var individual = Method(tab, "private async Task ToggleExpansionAsync(");
        AssertBefore(individual, "_expandRequestVersion++", "await EnsureChildrenAsync(");
        Assert.Contains("++parent.ExpandRequestVersion", individual);
        AssertBefore(individual, "requestVersion != parent.ExpandRequestVersion", "_browser.Refresh()");
        AssertBefore(individual, "_disposed || !_parentFiles.Contains(parent)", "_browser.Refresh()");
        var bulk = Method(tab, "private async Task ExpandAllAsync(");
        Assert.Contains("var requestVersion = ++_expandRequestVersion", bulk);
        AssertBefore(bulk, "requestVersion != _expandRequestVersion", "parent.IsExpanded = true");
        AssertBefore(bulk, "parent.IsExpanded = true", "_browser.Refresh()");
        var collapse = Method(tab, "private void CollapseAll_Click(");
        AssertBefore(collapse, "_expandRequestVersion++", "_browser.Refresh()");
        Assert.Contains("parent.ExpandRequestVersion++", collapse);
        AssertBefore(collapse, "parent.IsExpanded = false", "_browser.Refresh()");
    }

    [Fact]
    public void UnavailableAndParentSelections_CancelPreviewAndRemainNonPlaying()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var selection = Method(tab, "private async Task ShowSelectionAsync(");
        AssertBefore(selection, "!ReferenceEquals(_browser.SelectedEntry, entry)", "switch (entry)");
        AssertBefore(selection, "if (!sample.IsPlayable)", "await LoadAudioPreview(sample)");
        AssertBefore(selection, "ShowUnavailableSample(sample)", "await LoadAudioPreview(sample)");
        Assert.Contains("ReferenceEquals(_browser.SelectedEntry, parent)", selection);
        var tracked = Method(tab, "private async Task ObserveBrowserActionAsync(");
        AssertBefore(tracked, "_browserActions.Add(completion.Task)", "await action()");
        AssertBefore(tracked, "await action()", "completion.TrySetResult()");
        var parent = Method(tab, "private void ShowParentInfo(");
        // ClearPreview surrenders the shared preview's player, so the parent view cannot remain playing.
        // Live localization (9f457e11) binds the name and notice instead of assigning Text.
        AssertBefore(parent, "ClearPreview()", "LiveText.SetValue(PreviewFileNameText, TextBlock.TextProperty, parent.FileName)");
        var unavailable = Method(ReadApp("AudioConverterTabN64.cs"), "private void ShowUnavailableSample(");
        AssertBefore(unavailable, "ClearPreview()", "BindSamplePreviewName(sample)");
        Assert.Contains("sample.UnavailableReason", unavailable);
        Assert.Contains("LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, \"AudioPreview.N64Notice\")", unavailable);
        // ClearPreview, asserted first above, is what surrenders the shared preview's player here.
        Assert.DoesNotContain("StartPlayback", unavailable);
    }

    [Fact]
    public void PreviewPublication_RequiresCurrentChildIdentityBeforeCachingAndPlaying()
    {
        var tab = ReadApp("AudioConverterTab.xaml.cs");
        var admission = Method(tab, "private Task LoadAudioPreview(");
        Assert.Contains("private readonly LatestOnlyJob _previewJobs = new(maximumConcurrency: 1)", tab);
        Assert.Contains("_scanCts?.Token ?? new CancellationToken(true)", admission);
        AssertBefore(admission, "StopPlayback()", "if (!IsCurrentPreview(item, generation, CancellationToken.None))");
        AssertBefore(admission, "if (!IsCurrentPreview(item, generation, CancellationToken.None))", "source.AcquireLease()");
        AssertBefore(admission, "source.AcquireLease()", "return RunAudioPreviewAsync(item, source, inputLease, generation, autoplayVersion,");
        var preparation = Method(tab, "private async Task RunAudioPreviewAsync(");
        // Shared owns predecessor serialization and the selection token beyond this preparation task.
        // Shared's owning admission (d127011e) takes the lease even when it rejects the work.
        AssertBefore(preparation, "var token = sourceLifetime", "_previewJobs.RunOwnedRetainedOnContextAsync(");
        AssertBefore(preparation, "_previewJobs.RunOwnedRetainedOnContextAsync(async selectionToken =>", "if (IsCurrentPreview(item, generation, selectionToken))");
        AssertBefore(preparation, "if (IsCurrentPreview(item, generation, selectionToken))", "await PrepareAudioPreviewAsync(");
        AssertBefore(preparation, "await PrepareAudioPreviewAsync(", "}, inputLease, sourceLifetime);");
        Assert.DoesNotContain("transferred", preparation);
        var preview = Method(tab, "private async Task PrepareAudioPreviewAsync(");
        Assert.Contains("new AudioPreviewCacheKey(sample, null, vabSampleRate)", preview);
        Assert.DoesNotContain("new AudioPreviewCacheKey(sample.Parent", preview);
        AssertBefore(preview, "if (!sample.IsPlayable)", "await _media.ReplaceAsync(");
        Assert.Contains("decoders, preparationToken)", preview);
        ContainsCode(preview, "AudioPlayer.IsPresentationActive && autoplayVersion == AudioPlayer.PresentationVersion, token);");
        var input = Method(tab, "private async Task<PreparedMediaInput> PreparePlaybackInputAsync(");
        AssertBefore(input, "source.AcquireLease()", "await Task.Run(");
        Assert.Contains("vabSampleRate, midiOptions, cancellationToken)", input);
        AssertBefore(input, "cancellationToken.ThrowIfCancellationRequested()", "_previewCache[cacheKey] = cached;");
        AssertBefore(input, "sourceLease = null", "WindowsFirstMediaInput.CreateAsync(");
        Assert.Contains("WindowsFirstMediaInput.CreateAsync(decoderInput, owner, decoders, cancellationToken)",
            input);
        Assert.DoesNotContain("inputLease.DisposeAsync()", preparation);
        var current = Between(ReadApp("AudioConverterTabN64.cs"), "private bool IsCurrentPreview(",
            "private void ShowUnavailableSample(");
        Assert.Contains("_sourceReady && _source is { } source && IsCurrent(source) && !token.IsCancellationRequested", current);
        Assert.Contains("!_disposed && ReferenceEquals(_source, source) && !source.Snapshot.CancellationToken.IsCancellationRequested", tab);
        Assert.Contains("generation == _previewGeneration", current);
        Assert.Contains("ReferenceEquals(_browser.SelectedEntry, item)", current);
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
        Assert.DoesNotContain("new MediaPlayer", tab);
        Assert.DoesNotContain("AudioPlayer.SetPlayer", tab);
        var start = Method(tab, "private async Task PrepareAudioPreviewAsync(");
        AssertBefore(start, "await _playbackRetirement", "await _media.ReplaceAsync(");
        Assert.Contains("AudioPlayer.IsPresentationActive && autoplayVersion == AudioPlayer.PresentationVersion", start);
        Assert.Contains("_media.ClearAsync()", Method(tab, "private void StopPlayback("));
        var dispose = Method(tab, "private async Task CompleteDisposalAsync(");
        AssertBefore(dispose, "await _media.DisposeAsync()", "AudioPlayer.Dispose()");

    }

    /// <summary>Checks shared action/source ownership, exact task identity, cancellation and unchanged terminal row policy.</summary>
    [Fact]
    public void BatchController_PropagatesCancellationAndRetainsIdentityForQueuedTerminalStatus()
    {
        var source = ReadApp("AudioConverterTabConversionController.cs");
        Assert.Contains("ExportJobPresenter<AudioConverterTabConversionInput, AudioConvertResult>", source);
        var initialize = Method(source, "internal void Initialize(");
        ContainsCode(initialize, "new ExportJobPresenter<AudioConverterTabConversionInput, AudioConvertResult>( " +
            "new AudioConverterTabConversionOperation(), progress, status, cancel, localization, " +
            "static result => result.Success && !result.Skipped)");
        var presenter = ReadSource("../../shared/Multitool.Shared/src/Slfx77.Multitool.WinUI/Operations/TypedExportJobPresenter.cs");
        Assert.Contains("OwnedSequentialJob<TInput, TResult>", presenter);
        Assert.Contains("execution = _job.RunAsync(request, inputOwner, cancellationToken)",
            Method(presenter, "public Task<ExportPresentationResult<TInput, TResult>> RunAsync("));
        Assert.Contains("_job.Cancel()", Method(presenter, "public void Cancel()"));

        var constructor = Method(source, "internal AudioConverterTabConversionController()");
        ContainsCode(constructor, "RetainedWorkflowOperation.CreateBatchProjected(AudioSourceInput.GetRetirement, static () => { }, " +
            "static error => ExceptionDispatchInfo.Capture(error).Throw(), CancelCurrent, Messages)");
        // Only the retryable disposal marker (7cca6bb2) owns a completion; actions stay with Shared.
        var disposal = Method(source, "public ValueTask DisposeAsync()");
        var completeDisposal = Method(source, "private async Task CompleteDisposalAsync(");
        Assert.Contains("new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)", disposal);
        Assert.DoesNotContain("TaskCompletionSource", source.Replace(disposal, "").Replace(completeDisposal, ""));
        Assert.DoesNotContain("FinishAsync", source);
        Assert.DoesNotContain("_failedInputOwners", source);
        Assert.DoesNotContain("DrainCapturedActionAsync", source);
        Assert.DoesNotContain("new MediaInputOwner", source);
        var convert = Method(source, "public Task ConvertAsync(");
        ContainsCode(convert, "if (!_actionTask.IsCompleted) { return _actionTask; }");
        Assert.Contains("IReadOnlyList<AudioFileEntry>? sourceCatalog = null", convert);
        AssertBefore(convert, "var entries = parentFiles.ToArray()", "return _workflow.RunTrackedAsync(source.AcquireLease,");
        AssertBefore(convert, "var catalog = sourceCatalog?.ToArray() ?? entries", "return _workflow.RunTrackedAsync(source.AcquireLease,");
        AssertBefore(convert, "var outputStems = PlanOutputStems(entries, catalog)", "return _workflow.RunTrackedAsync(source.AcquireLease,");
        Assert.Contains("_workflow.CaptureInputFailure()", convert);
        var admitted = convert[convert.IndexOf("task =>", StringComparison.Ordinal)..];
        AssertBefore(admitted, "actionTask = task", "_actionTask = task");
        AssertBefore(admitted, "_actionTask = task", "_presentedAction = task");
        AssertBefore(admitted, "_presentedAction = task", "_latestStatusAction = task");
        AssertBefore(admitted, "_latestStatusAction = task", "presentation.Status.WithStatusAuthority(");
        ContainsCode(admitted, "() => !_disposed && ReferenceEquals(_latestStatusAction, task), CancellationToken.None)");
        AssertBefore(admitted, "_latestActionStatus = actionStatus", "_cancellationRequested = false");
        ContainsCode(convert, "() => RunOwnedAsync(actionTask!, entries, catalog, outputStems, outputDir, vabSampleRate, midiOptions, " +
            "(presentation.Dispatcher, actionStatus!), convertButton, cancelButton, conversionProgress, " +
            "_workflow.CaptureInputFailure())");
        var plan = Method(source, "private static IReadOnlyList<string> PlanOutputStems(");
        ContainsCode(plan, "AudioOutputStemPlanner.Plan(sourceCatalog " +
            ".Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath)).ToArray())");
        ContainsCode(plan, "if (ReferenceEquals(entries, sourceCatalog)) { return stems; }");
        Assert.Contains("new(ReferenceEqualityComparer.Instance)", plan);
        Assert.Contains("byReference.TryAdd(sourceCatalog[index], stems[index])", plan);
        Assert.Contains("entries.Select(entry => byReference.TryGetValue(entry, out var stem)", plan);

        // Trace the actual pinned owner: it publishes the same task before invoking the adapter,
        // retains the admitted source before UI callbacks, and retires failed children before that source.
        var retainedSource = ReadSource("../../shared/Multitool.Shared/src/Slfx77.Multitool.Core/Workflows/RetainedWorkflowOperation.cs");
        var tracked = Method(retainedSource, "public Task RunTrackedAsync(");
        // Shared's cleanup of November 18 (df2a65a5) passes the tracked flag positionally.
        ContainsCode(tracked, "return _operation.RunTrackedAsync(() => RunRetainedAsync(action, acquireSourceLease, true)");
        AssertBefore(tracked, "_trackedAction = task", "admitted?.Invoke(task)");
        var exclusiveSource = ReadSource("../../shared/Multitool.Shared/src/Slfx77.Multitool.Core/Workflows/ExclusiveWorkflowOperation.cs");
        // Shared routes tracked admission through one helper (a25fe2d7); its cleanup (df2a65a5) braced the guard.
        Assert.Contains("return AdmitTrackedAsync(action, admitted, false);",
            Method(exclusiveSource, "public Task RunTrackedAsync("));
        var sharedAdmission = Method(exclusiveSource, "private Task AdmitTrackedAsync(");
        ContainsCode(sharedAdmission, "if (_busy) { return _activeTask!; }");
        AssertBefore(sharedAdmission, "_pending.Add(completion.Task)",
            "CompleteTrackedAsync(action, admitted, completion, retainCompletion)");
        var trackedCompletion = Method(exclusiveSource, "private async Task CompleteTrackedAsync(");
        AssertBefore(trackedCompletion, "admitted?.Invoke(completion.Task)", "await action()");
        var retained = Method(retainedSource, "private async Task RunRetainedAsync(");
        AssertBefore(retained, "var lease = acquireSourceLease()",
            "if (tracked)\n            {\n                _refresh();\n            }");
        AssertBefore(retained, "var lease = acquireSourceLease()", "await action()");
        AssertBefore(retained, "_captureInputFailure = captureFailure", "await action()");
        AssertBefore(retained, "await action()", "new MediaInputOwner([.. failedInputs, lease])");
        AssertBefore(retained, "new MediaInputOwner([.. failedInputs, lease])", "_failedInputs.Add((owner, failure))");
        var capture = Method(retainedSource, "private void CaptureFailure(");
        AssertBefore(capture, "_projectFailure(error)", "observedInputs.Add(input)");
        AssertBefore(capture, "observedInputs.Add(input)", "failedInputs.Add(input)");

        var run = Method(source, "private async Task RunOwnedAsync(");
        Assert.Contains("Action<Exception> captureInputFailure", run);
        Assert.Contains("AudioFileEntry[] sourceCatalog", run);
        Assert.Contains("IReadOnlyList<string> outputStems", run);
        AssertBefore(run, "if (_disposed || _cancellationRequested)", "var batch =");
        ContainsCode(run, "new AudioConverterTabConversionBatch(entries, outputDir, vabSampleRate, midiOptions, outputStems, captureInputFailure) " +
            "{ SourceCatalog = sourceCatalog }");
        ContainsCode(run,
            "dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () => entry.Status = ExtractionStatus.Processing))");
        ContainsCode(run,
            "dispatcher.TryEnqueue(() => ApplyProgress(actionTask, () => { ApplyResult(item.Input.Entry, item.Result);");
        AssertBefore(run, "await presenter.RunAsync(request, cancellationToken: CancellationToken.None)", "result = presentationResult.Operation");
        AssertBefore(run, "result = presentationResult.Operation", "ThrowIfFailed(presentationResult)");
        var normalization = run[run.IndexOf("catch (Exception ex) when", StringComparison.Ordinal)..];
        AssertBefore(normalization, "captureInputFailure(ex)", "Trace.TraceError(");
        AssertBefore(normalization, "captureInputFailure(ex)", "entry.Details = ex.Message");
        var terminal = run[run.IndexOf("stopwatch.Stop();", StringComparison.Ordinal)..];
        Assert.Contains("result.Outcome == OperationJobOutcome.Canceled || _cancellationRequested", terminal);
        ContainsCode(terminal, "else { completedNormally = true; ApplyTerminal(actionTask, () => { " +
            "status.SetStatusResource(\"Status.AudioConversionCompleted\", result.Results.Count, stopwatch.Elapsed.TotalSeconds);");
        var finalizer = run[run.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertBefore(finalizer, "if (ReferenceEquals(_presentedAction, actionTask))",
            "ApplyPresentation(actionTask, () => conversionProgress.Value = completedNormally ? 100 : percentage)");
        AssertBefore(finalizer, "ApplyTerminal(actionTask", "foreach (var item in result.Results)");
        AssertBefore(finalizer, "foreach (var item in result.Results)", "cancelButton.Visibility = Visibility.Collapsed");
        ContainsCode(finalizer, "ApplyResult(item.Input.Entry, item.Result);");
        var progress = Method(source, "private void ApplyProgress(");
        ContainsCode(progress,
            "if (!_cancellationRequested && _presenter?.IsRunning == true && !actionTask.IsCompleted) { ApplyTerminal(actionTask, mutation); }");
        var applyTerminal = Method(source, "private void ApplyTerminal(");
        ContainsCode(applyTerminal, "if (!_disposed && ReferenceEquals(_actionTask, actionTask)) { mutation(); }");
        var requestCancellation = Method(source, "internal void CancelCurrent()");
        AssertBefore(requestCancellation, "_cancellationRequested = true", "_presenter?.Cancel()");
        Assert.Contains("public Task CancelAndDrainAsync() => _workflow.CancelAndDrainAsync();", source);
        var cancel = Method(retainedSource, "public Task CancelAndDrainAsync()");
        AssertBefore(cancel, "_reusableDrain = completion.Task", "CompleteReusableDrainAsync(_trackedAction, completion)");
        var drain = Method(retainedSource, "private async Task CompleteReusableDrainAsync(");
        AssertBefore(drain, "_operation.DrainAsync(", "await ObserveTrackedActionAsync(");
        AssertBefore(drain, "_cancel()", "await ObserveTrackedActionAsync(");
        AssertBefore(drain, "await ObserveTrackedActionAsync(", "await RetryFailedInputsAsync(failures)");
        var observed = Method(retainedSource, "private async Task ObserveTrackedActionAsync(");
        AssertBefore(observed, "await trackedAction",
            "if (ReferenceEquals(_trackedAction, trackedAction))\n            {\n                _trackedAction = null;");
        AssertBefore(disposal, "_disposal = completion.Task", "_ = CompleteDisposalAsync(completion)");
        AssertBefore(disposal, "_disposed = true", "_ = CompleteDisposalAsync(completion)");
        AssertBefore(completeDisposal, "_workflow.DisposeAsync().AsTask()", "await _presenter.DisposeAsync()");
        AssertBefore(completeDisposal, "await _presenter.DisposeAsync()", "await retirement");
        AssertBefore(completeDisposal, "ThrowRetirementFailures(failures)", "completion.TrySetResult()");

        var batch = ReadApp("AudioConverterTabConversionBatch.cs");
        Assert.Contains("Action<Exception> CaptureInputFailure", batch);
        Assert.Contains("SourceCatalog { get; init; } = Entries;", batch);
        var operation = ReadApp("AudioConverterTabConversionOperation.cs");
        var preflight = Method(operation, "private static void Preflight(");
        Assert.Contains("MidiAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        Assert.Contains("SmafAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        Assert.Contains("NokiaOtaOutputProtection.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        var execute = Method(operation, "public async Task<AudioConvertResult> ExecuteAsync(");
        ContainsCode(execute,
            "return AudioConverterTabOperations.ConvertFile(request.Entry, request.Batch.OutputDir, " +
            "request.Batch.VabSampleRate, request.Batch.OutputStems[request.Index], " +
            "request.Batch.MidiOptions, cancellationToken);");
        AssertBefore(execute, "request.Batch.CaptureInputFailure(error)",
            "if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)");
        AssertBefore(execute, "request.Batch.CaptureInputFailure(error)", "return new AudioConvertResult { ErrorMessage = error.Message }");
        ContainsCode(execute, "if (error is OperationCanceledException && cancellationToken.IsCancellationRequested) { throw; }");
        Assert.DoesNotContain("AudioSourceInput.GetRetirement", execute);
        var cancellation = execute[execute.LastIndexOf("catch (OperationCanceledException error)", StringComparison.Ordinal)..];
        Assert.Contains("when (cancellationToken.IsCancellationRequested)", cancellation);
        AssertBefore(cancellation, "request.Batch.CaptureInputFailure(error)", "throw new OperationCanceledException(cancellationToken)");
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

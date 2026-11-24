namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Wiring checks, not executed WinUI, playback, bounded-allocation measurements,
///     or native loop semantics. The DSP converter has separate behavioral tests.
///     Source operations have separate behavioral tests; these assertions establish
///     routing and guard order only.
/// </summary>
public sealed class WiiDspRoutingSourceContractTests
{
    [Fact]
    public void SharedByteDispatcher_ForwardsTheCallerTokenToDsp()
    {
        var source = ReadSource("Core/Formats/Audio/HandheldAudioFormatSupport.cs");
        Assert.Contains("\"DSP\" => WiiDspAudio.ConvertToWav(data, outputStem, outputDirectory, cancellationToken)",
            source);
        Assert.DoesNotContain("WiiDspAudio.ConvertToWav(data, outputStem, outputDirectory)", source);
    }

    /// <summary>Checks that batch conversion forwards the original source before any byte fallback.</summary>
    [Fact]
    public void GuiBatch_RoutesTheOriginalSourceBeforeMaterializingBytes()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var batch = Method(operations, "public static AudioConvertResult ConvertFile(");
        const string route = "return ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions,\n" +
                             "                cancellationToken: cancellationToken);";
        var dspRoute = Between(batch, "if (entry.AudioFormat is \"SMAF\" or \"MIDI\" or \"DSP\" or \"THAW XMA\"",
            "if (entry.AudioFormat == \"OTA\")");
        Assert.Contains(route, dspRoute);
        AssertBefore(batch, dspRoute, "source.ReadBytes()");
        Assert.Contains("var source = entry.Source;", batch);
        Assert.DoesNotContain("WiiDspAudio.ConvertToWav(data", batch);
        Assert.DoesNotContain("new FileSystemAssetSource", batch);
        AssertGuiSourceForwarding(operations);
        var dispatch = AssertSourceAwareDspDispatch();
        // Non-DSP dispatch retains the existing mobile/handheld/standard order.
        AssertBefore(dispatch, "MobileAudioFormatSupport.ConvertToWav(", "HandheldAudioFormatSupport.ConvertToWav(");
        AssertBefore(dispatch, "HandheldAudioFormatSupport.ConvertToWav(", "StandardAudioFormatSupport.ConvertToWav(");
    }

    /// <summary>Checks direct DSP admission and the retained WAV fallback under the original source lease.</summary>
    [Fact]
    public void GuiPreview_KeepsSourceIdentityCancellationAndFailureBeforePublishedWavLookup()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var outer = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("ConvertFilePreview(parent, conversionDir, midiOptions, cancellationToken)", outer);
        var preview = Method(operations, "private static string? ConvertFilePreview(");
        var branch = Between(preview, "if (parent.AudioFormat == \"DSP\")", "var data =");
        const string convert = "ConvertResolved(parent, tempDir, dspStem, cancellationToken: cancellationToken)";
        AssertBefore(branch, convert, "cancellationToken.ThrowIfCancellationRequested();");
        AssertBefore(branch, "cancellationToken.ThrowIfCancellationRequested();", "if (!dspResult.Success)");
        AssertBefore(branch, "throw new InvalidDataException(", "File.Exists(dspWavPath)");
        Assert.Contains("dspResult.ErrorMessage ?? \"Failed to decode Nintendo DSP-ADPCM stream\"", branch);
        Assert.DoesNotContain("ReadBytes", branch);
        Assert.DoesNotContain("catch", branch);
        Assert.DoesNotContain("CancellationToken.None", branch);
        AssertGuiSourceForwarding(operations);
        AssertSourceAwareDspDispatch();

        var pane = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        var prepare = NormalizeWhitespace(Method(pane, "private async Task<PreparedMediaInput> PreparePlaybackInputAsync("));
        var direct = Between(prepare,
            "else if (item is AudioFileEntry { AudioFormat: \"DSP\", AudioNotice: null } dspParent &&",
            "// A clean unsupported game profile");
        Assert.Contains("preparedFile = await Task.Run(() => DspPlaybackPreparation.TryPrepareAsync(" +
                        " dspParent.Source, dspParent.FileName, dspParent.Size, cancellationToken), cancellationToken)",
            direct);
        Assert.Contains("preparedPath = preparedFile.FilePath;", direct);
        Assert.Contains("originalName = EntryLeaf(dspParent.FileName);", direct);
        Assert.DoesNotContain("ReadBytes", direct);
        Assert.DoesNotContain("CancellationToken.None", direct);
        AssertBefore(prepare, "sourceLease = source.AcquireLease();", direct);
        AssertBefore(prepare, direct, "AudioConverterTabOperations.ConvertForPreview(");
        var native = Between(prepare,
            "cancellationToken.ThrowIfCancellationRequested(); var decoderInput",
            "catch (Exception error)");
        Assert.Contains("var owner = preparedFile is null ? new MediaInputOwner(sourceLease)" +
                        " : new MediaInputOwner(preparedFile, sourceLease);", native);
        AssertBefore(native, "new MediaInputOwner(preparedFile, sourceLease)", "preparedFile = null;");
        AssertBefore(native, "preparedFile = null;", "sourceLease = null;");
        AssertBefore(native, "sourceLease = null;",
            "return await WindowsFirstMediaInput.CreateAsync(decoderInput, owner, decoders, _waveformCache, cancellationToken);");
        var failure = prepare[prepare.IndexOf("catch (Exception error)", StringComparison.Ordinal)..];
        AssertBefore(failure, "pending.Add(staging);", "pending.Add(sourceLease);");
        AssertBefore(failure, "pending.Add(sourceRetirement);", "pending.Add(sourceLease);");
        AssertBefore(failure, "pending.Add(preparedFile);", "pending.Add(sourceLease);");
        AssertBefore(failure, "new MediaInputOwner([.. pending])", "_retiredPreviewOwners.Add(owner);");
        AssertBefore(failure, "_retiredPreviewOwners.Add(owner);", "throw;");
        Assert.DoesNotContain("source.DisposeAsync()", prepare);
    }

    /// <summary>Checks the token-aware DSP route precedes complete-source VAG without materializing either input.</summary>
    [Fact]
    public void Cli_UsesOneTokenAwarePhysicalRouteForOrdinaryAndDisambiguatedStems()
    {
        var source = ReadSource("CLI/AudioCommand.cs");
        var convert = Method(source, "private static AudioConvertResult ConvertFile(");
        const string route = "ConvertHeaderlessAudio(file, outputStem, outputDirectory, sampleRate, cancellationToken)";
        AssertBefore(convert, "if (extension.Length == 0)", route);
        AssertBefore(convert, route, "var legacyStem = Path.GetFileNameWithoutExtension(file);");
        Assert.DoesNotContain("WiiDspAudio.ConvertToWav(data", convert);
        var headerless = NormalizeWhitespace(Method(source, "private static AudioConvertResult ConvertHeaderlessAudio("));
        const string dspRoute = "ConvertResolved(filePath, \"DSP\", outputStem, outputDirectory, sampleRate," +
                                " cancellationToken: cancellationToken)";
        AssertBefore(headerless, "WiiDspAudio.Probe(filePath, cancellationToken)", dspRoute);
        const string vagRoute = "ConvertResolved(filePath, \"VAG\", outputStem, outputDirectory, sampleRate," +
                                " cancellationToken: cancellationToken, requireCompleteVagInput: true)";
        AssertBefore(headerless, dspRoute, vagRoute);
        Assert.DoesNotContain("File.ReadAllBytes", headerless);
        Assert.DoesNotContain("ReadBytes()", headerless);
        Assert.DoesNotContain("payload:", headerless);
        var resolved = NormalizeWhitespace(Method(source, "private static AudioConvertResult ConvertResolved("));
        Assert.Contains("var effectiveRate = format == \"VAB\" && sampleRate <= 0 ? VabExtractor.DefaultSampleRate : sampleRate;",
            resolved);
        Assert.Contains("new AudioConversionRequest(new FileSystemAssetSource(file), Path.GetFileName(file), format,",
            resolved);
        Assert.Contains("outputDirectory, outputStem, effectiveRate, midiOptions)" +
                        " { Payload = payload, RequireCompleteVagInput = requireCompleteVagInput };", resolved);
        Assert.Contains("return ExecuteWithInputRetirement(() => AudioConversionOperations.Execute(request, cancellationToken));",
            resolved);
        var retirement = Method(source, "internal static TResult ExecuteWithInputRetirement<TResult>(");
        AssertBefore(retirement, "AudioSourceInput.GetRetirement(failure)",
            "retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();");
        AssertBefore(retirement, "failure.Data[PendingRetirementDataKey] = retirement;", "throw;");
        AssertSourceAwareDspDispatch();
        var payload = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult ConvertPayload(");
        Assert.Contains("\"VAG\" => VagDecoder.ConvertToWav(data, stem, output, request.SampleRate, cancellationToken)", payload);
        var dispatch = NormalizeWhitespace(Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult Convert("));
        var completeVag = Between(dispatch, "if (request.Payload is null && request.AudioFormat == \"VAG\")",
            "if (request.Payload is null && request.AudioFormat == \"KVAG\")");
        Assert.Contains("return request.RequireCompleteVagInput" +
                        " ? VagDecoder.ConvertCompleteSourceToWav(source, stem, output, request.SampleRate, cancellationToken)" +
                        " : VagDecoder.ConvertSourceToWav(source, stem, output, request.SampleRate, cancellationToken);",
            completeVag);
        AssertBefore(dispatch, completeVag, "var data = request.Payload ?? source.ReadBytes();");
        var failure = headerless[headerless.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
        AssertBefore(failure, "cancellationToken.ThrowIfCancellationRequested();", "return new AudioConvertResult");
    }

    [Fact]
    public void GuiAndCliDiscovery_KeepDspBeforeTheCommonVagSourceGate()
    {
        var cli = ReadSource("CLI/AudioCommand.cs");
        // Discovery moved from Execute into ExecuteCore with the captured catalog (a8c316ac).
        Assert.Contains(".Where(file => IsSupportedHeaderlessAudio(file, cancellationToken))",
            Method(cli, "private static int ExecuteCore("));
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        Assert.Contains(".Where(file => IsSupportedHeaderlessAudioFile(file, cancellationToken))",
            Method(operations, "public static List<string> FindAudioFiles("));
        foreach (var probe in new[]
                 {
                     Method(cli, "private static bool IsSupportedHeaderlessAudio("),
                     Method(operations, "private static bool IsSupportedHeaderlessAudioFile(")
                 })
        {
            AssertBefore(probe, "WiiDspAudio.Probe(filePath, cancellationToken)", "return true;");
            AssertBefore(probe, "return true;",
                "VagDecoder.ProbeHeaderlessSource(new FileSystemAssetSource(filePath), cancellationToken)");
            var failure = probe[probe.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
            AssertBefore(failure, "cancellationToken.ThrowIfCancellationRequested();", "return false;");
        }

        var summary = Method(ReadSource("Core/FormatProbeAudio.cs"),
            "private static FormatProbe.FormatProbeResult ProbeHeaderlessAudio(");
        AssertBefore(summary, "WiiDspAudio.Probe(filePath)",
            "VagDecoder.ProbeHeaderlessSource(new FileSystemAssetSource(filePath))");
        Assert.DoesNotContain("File.ReadAllBytes", summary);
        Assert.Contains("catch (Exception failure) when (AudioSourceInput.GetRetirement(failure) is null)", summary);
        Assert.Contains("Nintendo DSP-ADPCM", summary);
    }

    /// <summary>Checks physical and admitted archive DSP metadata bypass byte probing without stale publication.</summary>
    [Fact]
    public void GuiRowsAndDuration_AvoidPhysicalDspByteReadsAndRetainStalePublicationGuard()
    {
        var source = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        var folder = Method(source, "private static AudioScanResult ScanFolder(");
        Assert.Contains("FindAudioFiles(path, latePlatformMetadata, token)", folder);
        Assert.Contains("}), source, token)", folder);
        var archive = Method(source, "private static AudioScanResult ScanArchive(");
        Assert.Contains("BuildAudioScan(assets, sourceOwner, token)", archive);
        var scan = Method(source, "private static AudioScanResult BuildAudioScan(");
        Assert.Contains("ExploreSourceLifetime sourceOwner, CancellationToken cancellationToken", scan);
        Assert.Contains("asset.Source.FileSystemPath is { } dspPath", scan);
        Assert.Contains("WiiDspAudio.Probe(dspPath, cancellationToken)", scan);
        var normalizedScan = NormalizeWhitespace(scan);
        Assert.Contains("var sourceDspMetadata = AudioConverterTabOperations.CanUseDspScanMetadata(asset.DspMetadata)" +
                        " ? asset.DspMetadata : null;", normalizedScan);
        Assert.Contains("var isDsp = isPhysicalDsp || sourceDspMetadata is not null;", normalizedScan);
        Assert.Contains("var preparedDuration = sourceDspMetadata?.DurationSeconds" +
                        " ?? (isLatePlatform ? lateMetadata?.DurationSeconds : asset.StandardDurationSeconds);", normalizedScan);
        var byteProbe = Between(scan, "if (!isDsp && !isLatePlatform && streamedMobileFormat is null)", "string audioFormat;");
        Assert.Contains("probeData = asset.Source.ReadBytes();", byteProbe);
        var dspFormat = Between(scan, "else if (isDsp)", "else if (streamedMobileFormat is not null)");
        Assert.Contains("audioFormat = \"DSP\";", dspFormat);
        Assert.Contains("AudioFormat = audioFormat,", scan);
        Assert.Contains("Source = asset.Source,", scan);
        Assert.Contains("StandardMetadataPrepared = asset.StandardMetadataPrepared || isLatePlatform" +
                        " || streamedMobileFormat is not null || sourceDspMetadata is not null,", normalizedScan);
        Assert.Contains("DurationSeconds = preparedDuration,", scan);
        var admittedMetadata = Method(ReadSource("App/Tabs/AudioConverterTabOperations.cs"),
            "internal static bool CanUseDspScanMetadata(");
        Assert.Contains("return metadata is not null && metadata.SampleCount != BinaryPrimitives.ReadInt32BigEndian(\"FSB3\"u8);",
            admittedMetadata);
        var startMetadata = Method(source, "private void StartAudioMetadataProbe()");
        Assert.Contains("!parent.StandardMetadataPrepared", startMetadata);
        Assert.Contains("_metadataTask = RunAudioMetadataProbeAsync(entries, source, dispatcher, token);", startMetadata);
        var metadata = Method(source, "private async Task RunAudioMetadataProbeAsync(");
        AssertBefore(metadata, "sourceLease = source.AcquireLease();", "await Task.Run(");
        var dspMetadata = Between(metadata, "else if (entry is { AudioFormat: \"DSP\", Source.FileSystemPath: { } dspPath })",
            "else if (entry.AudioFormat == \"VID\")");
        Assert.Contains("WiiDspAudio.Probe(dspPath, token)?.DurationSeconds", dspMetadata);
        Assert.DoesNotContain("ReadBytes", dspMetadata);
        AssertBefore(metadata, dspMetadata, "var data = entry.Source.ReadBytes();");
        var publication = Between(metadata, "dispatcher.TryEnqueue(() =>", "catch (OperationCanceledException)");
        AssertBefore(publication, "if (_disposed || token.IsCancellationRequested || !_parentFiles.Contains(entry))",
            "entry.DurationSeconds = duration;");
        AssertBefore(metadata, "new MediaInputOwner(retirement, sourceLease)",
            "await RetainFailedAudioProbeAsync(error, inputs);");
    }

    /// <summary>Checks canceled scans retain failed children and delegate unpublished-root cleanup without escaping callbacks.</summary>
    [Fact]
    public void CanceledDspScans_DoNotEscapeAsyncVoidHandlersOrLeakPartialRomSessions()
    {
        var source = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        Assert.Contains("LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false)", source);
        Assert.Contains("LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true)", source);
        var load = Method(source, "private async Task LoadSourceAsync(");
        Assert.Contains("_scanTask = RunAudioScanAsync(", load);
        var scan = Method(source, "private async Task RunAudioScanAsync(");
        var canceled = Between(scan, "catch (OperationCanceledException error) when (token.IsCancellationRequested)",
            "catch (Exception error)");
        Assert.Contains("AudioSourceInput.GetRetirement(error) is { } retirement", canceled);
        AssertBefore(canceled, "new MediaInputOwner(retirement, source)",
            "await RetainFailedAudioProbeAsync(error, failedInputs);");
        Assert.DoesNotContain("source.DisposeAsync()", canceled);
        Assert.Contains("foreach (var entry in scan.Entries)", scan);
        AssertBefore(scan, "if (!IsCurrent(source) || token.IsCancellationRequested)", "_parentFiles.Add(entry)");
        var finalizer = scan[scan.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertBefore(finalizer, "if (failedInputs is not null)", "if (!published && ReferenceEquals(_source, source))");
        var failedTransfer = Between(finalizer, "if (failedInputs is not null)",
            "if (!published && ReferenceEquals(_source, source))");
        Assert.Contains("_pendingSourceRetirements.Remove(source);", failedTransfer);
        var unpublished = Between(finalizer, "if (!published && ReferenceEquals(_source, source))", "UpdateUiState();");
        Assert.Contains("if (failedInputs is null) { _pendingSourceRetirements.Add(source); }",
            NormalizeWhitespace(unpublished));
        AssertBefore(unpublished, "_pendingSourceRetirements.Add(source);",
            "if (failedInputs is null && _resetTask is not { IsCompleted: false })");
        AssertBefore(unpublished, "if (failedInputs is null && _resetTask is not { IsCompleted: false })",
            "var retirement = _retiredSources.Own(source)!;");
        AssertBefore(unpublished, "var retirement = _retiredSources.Own(source)!;",
            "_pendingSourceRetirements.Remove(source);");
        AssertBefore(unpublished, "_pendingSourceRetirements.Remove(source);", "await retirement.DisposeAsync();");
        Assert.Contains("catch (Exception error) { Trace.TraceError(\"Audio scan cleanup failed: {0}\", error); }",
            NormalizeWhitespace(unpublished));
        Assert.DoesNotContain("source.DisposeAsync()", unpublished);
        var build = Method(source, "private static AudioScanResult BuildAudioScan(");
        AssertBefore(build, "sourceOwner.RegisterResource(session)", "entries.Add(row)");
        var failure = build[build.IndexOf("catch\n", StringComparison.Ordinal)..];
        AssertBefore(failure, "session.Dispose()", "throw;");
    }

    /// <summary>Checks nested inputs and dependent operations drain before roots transfer to retryable Shared cleanup.</summary>
    [Fact]
    public void ArchiveScan_TracksUnpublishedBackendsAndClaimsOwnershipBeforePublishingRows()
    {
        var source = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        var archive = Method(source, "private static AudioScanResult ScanArchive(");
        AssertBefore(archive, "sourceOwner.BorrowArchive()", "pending.Enqueue(backend)");
        AssertBefore(archive, "sourceOwner.OpenNested(current, archiveEntry, token)", "pending.Enqueue(nested)");
        Assert.DoesNotContain("ArchiveAssetBackend.TryOpen", archive);
        var publication = Method(source, "private async Task RunAudioScanAsync(");
        AssertBefore(publication, "source.CompleteScan()", "_parentFiles.Add(entry)");
        var lifetime = ReadSource("Core/Formats/Archives/ExploreSourceLifetime.cs");
        var nested = Method(lifetime, "internal ArchiveAssetBackend? OpenNested(");
        var afterOpen = nested[nested.IndexOf("var child = _openNested", StringComparison.Ordinal)..];
        AssertBefore(afterOpen, "RegisterChild(child.FileSystem, parentOccurrence, ordinal)",
            "cancellationToken.ThrowIfCancellationRequested()");
        AssertBefore(afterOpen, "RegisterChild(child.FileSystem, parentOccurrence, ordinal)",
            "Snapshot.CancellationToken.ThrowIfCancellationRequested()");
        var register = Method(lifetime, "private void RegisterChild(");
        AssertBefore(register, "_nested.Add(child)", "_fileSystems.Add(child, new ExploreArchiveOccurrence(");
        AssertBefore(register, "_nested.Add(child)", "new ExploreArchiveEntryIndex(Snapshot.Source.Id, child.Entries)");
        var freeze = Method(lifetime, "private void FreezeOwners()");
        AssertBefore(freeze, "_resources[_resources.Count - i - 1]", "_nested[_nested.Count - i - 1]");
        AssertBefore(freeze, "_nested[_nested.Count - i - 1]", "owners[^1] = _sourceLease");
        // The owning snapshot outlives every preview, metadata probe, conversion and child enumeration.
        var reset = Method(source, "private async Task ResetSourceAsync()");
        AssertBefore(reset, "await Task.WhenAll(_scanTask, _metadataTask, DrainPreviewJobsAsync(shutdown: false), _playbackRetirement, conversionDrain,",
            "await retired.DisposeAsync()");
        Assert.Contains("browserDrain, Task.WhenAll(_browserActions.ToArray())", reset);
        Assert.Contains("Task.WhenAll(_childLoads.Values)", reset);
        AssertBefore(reset, "await retired.DisposeAsync()", "var pending = _pendingSourceRetirements.ToArray();");
        var retirement = Between(reset, "var pending = _pendingSourceRetirements.ToArray();", "if (failures.Count > 0)");
        AssertBefore(retirement, "firstAttempts[index] = _retiredSources.Own(pending[index]);",
            "_pendingSourceRetirements.Remove(pending[index]);");
        AssertBefore(retirement, "_pendingSourceRetirements.Remove(pending[index]);",
            "await _retiredSources.RetryFailedAsync();");
        AssertBefore(retirement, "await _retiredSources.RetryFailedAsync();", "foreach (var attempt in firstAttempts)");
        AssertBefore(retirement, "foreach (var attempt in firstAttempts)", "await attempt.DisposeAsync();");
        AssertBefore(retirement, "await attempt.DisposeAsync();", "!_retiredSources.HasPending");
        Assert.Contains("failures.Count == 0 && !_retiredSources.HasPending && _pendingSourceRetirements.Count == 0",
            retirement);
        AssertBefore(retirement, "!_retiredSources.HasPending", "Directory.Delete(_tempDir, true);");
        Assert.DoesNotContain("await source.DisposeAsync()", reset);
    }

    /// <summary>Checks that the GUI transfers its original source and options through registered worker dispatch.</summary>
    /// <param name="operations">The current GUI conversion adapter source.</param>
    private static void AssertGuiSourceForwarding(string operations)
    {
        var resolved = NormalizeWhitespace(Method(operations, "private static AudioConvertResult ConvertResolved("));
        Assert.Contains("new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,", resolved);
        Assert.Contains("outputDirectory, outputStem, sampleRate, midiOptions)" +
                        " { Payload = payload, BankSampleIndex = bankSampleIndex };", resolved);
        AssertBefore(resolved, "new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,",
            "return AudioConversionOperations.Execute(request, cancellationToken);");
        Assert.Contains("return AudioConversionOperations.Execute(request, cancellationToken);", resolved);
        Assert.DoesNotContain("new FileSystemAssetSource", resolved);
    }

    /// <summary>Follows the declared DSP registration to the token-aware original source and byte decoder branches.</summary>
    /// <returns>The format dispatcher for checks of the remaining decoder precedence.</returns>
    private static string AssertSourceAwareDspDispatch()
    {
        var registered = ReadSource("Core/Formats/Audio/AudioConversionOperations.cs");
        Assert.Contains("(\"DSP\", \"audio.convert.dsp\", \"Audio.Convert.DSP\")", registered);
        var registeredExecute = Method(registered, "internal static AudioConvertResult Execute(");
        AssertBefore(registeredExecute, "cancellationToken.ThrowIfCancellationRequested();",
            "registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>");
        Assert.Contains("RegisterFormat(registry, format, new AudioConversionOperation());", registeredExecute);
        Assert.Contains("registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>(format.Id, request,\n" +
                        "                cancellationToken)", registeredExecute);
        var register = Method(registered, "private static void RegisterFormat(");
        Assert.Contains("new AudioFormatConversionOperation(format.Format, operation)", register);
        var admitted = Method(ReadSource("Core/Formats/Audio/AudioFormatConversionOperation.cs"),
            "public Task<AudioConvertResult> ExecuteAsync(");
        AssertBefore(admitted, "cancellationToken.ThrowIfCancellationRequested();",
            "return _operation.ExecuteAsync(request, cancellationToken);");
        var operation = ReadSource("Core/Formats/Audio/AudioConversionOperation.cs");
        var executeAsync = Method(operation, "public async Task<AudioConvertResult> ExecuteAsync(");
        AssertBefore(executeAsync, "cancellationToken.ThrowIfCancellationRequested()", "Convert(request, cancellationToken)");
        var execute = Method(operation, "internal static AudioConvertResult Execute(");
        AssertBefore(execute, "cancellationToken.ThrowIfCancellationRequested()", "Convert(request, cancellationToken)");
        var dispatch = Method(operation, "private static AudioConvertResult Convert(");
        Assert.Contains("var source = request.Source;", dispatch);
        var dsp = Between(dispatch, "case \"DSP\":", "var data = request.Payload ?? source.ReadBytes();");
        Assert.Contains("request.Payload is { } dsp", dsp);
        Assert.Contains("? WiiDspAudio.ConvertToWav(dsp, stem, output, cancellationToken)", dsp);
        Assert.Contains(": WiiDspAudio.ConvertToWav(source, stem, output, cancellationToken)", dsp);
        var streaming = Method(ReadSource("Core/Formats/Audio/WiiDspAudio.Streaming.cs"),
            "public static AudioConvertResult ConvertToWav(\n        AssetSource source");
        AssertBefore(streaming, "if (source.FileSystemPath is { } path)",
            "ConvertToWav(path, outputStem, outputDirectory, cancellationToken)");
        AssertBefore(streaming, "ConvertToWav(path, outputStem, outputDirectory, cancellationToken)",
            "AudioSourceInput.PrepareSnapshot(source, cancellationToken)");
        AssertBefore(streaming, "AudioSourceInput.PrepareSnapshot(source, cancellationToken)",
            "ConvertStreamToWav(snapshot.Stream, snapshot.Stream, outputStem, outputDirectory,");
        Assert.DoesNotContain("source.ReadBytes()", streaming);
        return dispatch;
    }

    /// <summary>Normalizes whitespace while retaining exact identifiers, arguments and control-flow tokens.</summary>
    /// <param name="source">The already bounded method or branch to compare.</param>
    /// <returns>The same tokens separated by single spaces where whitespace existed.</returns>
    private static string NormalizeWhitespace(string source) =>
        string.Join(' ', source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void AssertBefore(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        var end = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Expected '{first}' before '{second}'.");
    }

    private static string Method(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method: {declaration}");
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing method end: {declaration}");
        return source[start..end];
    }

    private static string Between(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        var end = source.IndexOf(second, start >= 0 ? start : 0, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Missing bounded section: {first} / {second}");
        return source[start..end];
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

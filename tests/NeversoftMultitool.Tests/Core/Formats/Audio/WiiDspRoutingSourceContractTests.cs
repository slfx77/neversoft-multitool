namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Wiring checks, not executed WinUI, playback, bounded-allocation measurements,
///     or native loop semantics. The DSP converter has separate behavioral tests.
///     Archive AssetSource reads remain materialized; only physical DSP routes are
///     asserted to bypass whole-source byte arrays here.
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

    [Fact]
    public void GuiBatch_RoutesTheOriginalSourceBeforeMaterializingBytes()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var batch = Method(operations, "public static AudioConvertResult ConvertFile(");
        const string route = "return ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions,\n" +
                             "                cancellationToken: cancellationToken);";
        AssertBefore(batch, "if (entry.AudioFormat is \"SMAF\" or \"MIDI\" or \"DSP\" or \"THAW XMA\"", route);
        AssertBefore(batch, route, "source.ReadBytes()");
        Assert.Contains("var source = entry.Source;", batch);
        Assert.DoesNotContain("WiiDspAudio.ConvertToWav(data", batch);
        Assert.DoesNotContain("new FileSystemAssetSource", batch);
        AssertGuiSourceForwarding(operations);
        var dispatch = AssertSourceAwareDspDispatch();
        // Non-DSP dispatch retains the existing mobile/handheld/standard order.
        AssertBefore(dispatch, "MobileAudioFormatSupport.ConvertToWav(", "HandheldAudioFormatSupport.ConvertToWav(");
        AssertBefore(dispatch, "HandheldAudioFormatSupport.ConvertToWav(", "StandardAudioFormatSupport.ConvertToWav(");
    }

    [Fact]
    public void GuiPreview_KeepsSourceIdentityCancellationAndFailureBeforePublishedWavLookup()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var outer = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("ConvertFilePreview(parent, conversionDir, midiOptions, cancellationToken)", outer);
        var preview = Method(operations, "private static string? ConvertFilePreview(");
        var branch = Between(preview, "if (parent.AudioFormat == \"DSP\")", "var data = parent.Source.ReadBytes();");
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
    }

    [Fact]
    public void Cli_UsesOneTokenAwarePhysicalRouteForOrdinaryAndDisambiguatedStems()
    {
        var source = ReadSource("CLI/AudioCommand.cs");
        var convert = Method(source, "private static AudioConvertResult ConvertFile(");
        const string route = "ConvertHeaderlessAudio(file, outputStem, outputDirectory, sampleRate, cancellationToken)";
        AssertBefore(convert, "if (extension.Length == 0)", route);
        AssertBefore(convert, route, "var legacyStem = Path.GetFileNameWithoutExtension(file);");
        Assert.DoesNotContain("WiiDspAudio.ConvertToWav(data", convert);
        var headerless = Method(source, "private static AudioConvertResult ConvertHeaderlessAudio(");
        const string dspRoute = "ConvertResolved(filePath, \"DSP\", outputStem, outputDirectory, sampleRate,\n" +
                                "                    cancellationToken: cancellationToken)";
        AssertBefore(headerless, "WiiDspAudio.Probe(filePath, cancellationToken)", dspRoute);
        AssertBefore(headerless, dspRoute, "File.ReadAllBytes(filePath)");
        Assert.Contains("ConvertResolved(filePath, \"VAG\", outputStem, outputDirectory, sampleRate,\n" +
                        "                payload: data, cancellationToken: cancellationToken)", headerless);
        var resolved = Method(source, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("var effectiveRate = format == \"VAB\" && sampleRate <= 0 ? VabExtractor.DefaultSampleRate : sampleRate;",
            resolved);
        Assert.Contains("new AudioConversionRequest(new FileSystemAssetSource(file), Path.GetFileName(file), format,",
            resolved);
        Assert.Contains("outputDirectory, outputStem, effectiveRate, midiOptions) { Payload = payload }", resolved);
        Assert.Contains("return AudioConversionOperation.Execute(request, cancellationToken);", resolved);
        AssertSourceAwareDspDispatch();
        var payload = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult ConvertPayload(");
        Assert.Contains("\"VAG\" => VagDecoder.ConvertToWav(data, stem, output, request.SampleRate)", payload);
        var failure = headerless[headerless.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
        AssertBefore(failure, "cancellationToken.ThrowIfCancellationRequested();", "return new AudioConvertResult");
    }

    [Fact]
    public void GuiAndCliDiscovery_UseCancellablePathProbesBeforeTheLegacyByteFallback()
    {
        var cli = ReadSource("CLI/AudioCommand.cs");
        Assert.Contains(".Where(file => IsSupportedHeaderlessAudio(file, cancellationToken))",
            Method(cli, "internal static int Execute("));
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
            AssertBefore(probe, "return true;", "File.ReadAllBytes(filePath)");
            Assert.Contains("VagDecoder.Probe(data)", probe);
            var failure = probe[probe.IndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
            AssertBefore(failure, "cancellationToken.ThrowIfCancellationRequested();", "return false;");
        }

        var summary = Method(ReadSource("Core/FormatProbeAudio.cs"),
            "private static FormatProbe.FormatProbeResult ProbeHeaderlessAudio(");
        AssertBefore(summary, "WiiDspAudio.Probe(filePath)", "File.ReadAllBytes(filePath)");
        Assert.Contains("Nintendo DSP-ADPCM", summary);
    }

    [Fact]
    public void GuiRowsAndDuration_AvoidPhysicalDspByteReadsAndRetainStalePublicationGuard()
    {
        var source = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        var folder = Method(source, "private static AudioScanResult ScanFolder(");
        Assert.Contains("FindAudioFiles(path, token)", folder);
        Assert.Contains("}), source, token)", folder);
        var archive = Method(source, "private static AudioScanResult ScanArchive(");
        Assert.Contains("BuildAudioScan(assets, sourceOwner, token)", archive);
        var scan = Method(source, "private static AudioScanResult BuildAudioScan(");
        Assert.Contains("ExploreSourceLifetime sourceOwner, CancellationToken cancellationToken", scan);
        Assert.Contains("asset.Source.FileSystemPath is { } dspPath", scan);
        Assert.Contains("WiiDspAudio.Probe(dspPath, cancellationToken)", scan);
        Assert.Contains("var probeData = !isPhysicalDsp &&", scan);
        Assert.Contains("AudioFormat = isPhysicalDsp", scan);
        Assert.Contains("? \"DSP\"", scan);
        var metadata = Method(source, "private void StartAudioMetadataProbe()");
        Assert.Contains("entry is { AudioFormat: \"DSP\", Source.FileSystemPath: { } dspPath }", metadata);
        AssertBefore(metadata, "WiiDspAudio.Probe(dspPath, token)?.DurationSeconds",
            "data = entry.Source.ReadBytes();");
        Assert.Contains("else\n                    {\n                        data = entry.Source.ReadBytes();",
            metadata);
        AssertBefore(metadata, "if (_disposed || token.IsCancellationRequested || !_parentFiles.Contains(entry))",
            "entry.DurationSeconds = duration;");
    }

    [Fact]
    public void CanceledDspScans_DoNotEscapeAsyncVoidHandlersOrLeakPartialRomSessions()
    {
        var source = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        Assert.Contains("LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, false)", source);
        Assert.Contains("LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true)", source);
        var load = Method(source, "private async Task LoadSourceAsync(");
        Assert.Contains("_scanTask = RunAudioScanAsync(", load);
        var scan = Method(source, "private async Task RunAudioScanAsync(");
        Assert.Contains("catch (OperationCanceledException) when (token.IsCancellationRequested)", scan);
        Assert.Contains("foreach (var entry in scan.Entries)", scan);
        AssertBefore(scan, "if (!IsCurrent(source) || token.IsCancellationRequested)", "_parentFiles.Add(entry)");
        var finalizer = scan[scan.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertBefore(finalizer, "if (!published && ReferenceEquals(_source, source))", "await source.DisposeAsync()");
        AssertBefore(finalizer, "_retiredSources.Add(source)", "await source.DisposeAsync()");
        AssertBefore(finalizer, "await source.DisposeAsync()", "_retiredSources.Remove(source)");
        var build = Method(source, "private static AudioScanResult BuildAudioScan(");
        AssertBefore(build, "sourceOwner.RegisterResource(session)", "entries.Add(row)");
        var failure = build[build.IndexOf("catch\n", StringComparison.Ordinal)..];
        AssertBefore(failure, "session.Dispose()", "throw;");
    }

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
        AssertBefore(reset, "await Task.WhenAll(_scanTask, _metadataTask, _previewTask, _playbackRetirement, conversionDrain,",
            "await retired.DisposeAsync()");
        Assert.Contains("browserDrain, Task.WhenAll(_browserActions.ToArray())", reset);
        Assert.Contains("Task.WhenAll(_childLoads.Values)", reset);
        var retirement = reset[reset.IndexOf("foreach (var retired in _retiredSources.ToArray())", StringComparison.Ordinal)..];
        AssertBefore(retirement, "await retired.DisposeAsync()", "_retiredSources.Remove(retired)");
    }

    private static void AssertGuiSourceForwarding(string operations)
    {
        var resolved = Method(operations, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,", resolved);
        Assert.Contains("outputDirectory, outputStem, sampleRate, midiOptions) { Payload = payload }", resolved);
        Assert.Contains("return AudioConversionOperation.Execute(request, cancellationToken);", resolved);
        Assert.DoesNotContain("new FileSystemAssetSource", resolved);
    }

    private static string AssertSourceAwareDspDispatch()
    {
        var operation = ReadSource("Core/Formats/Audio/AudioConversionOperation.cs");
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
        AssertBefore(streaming, "ConvertToWav(path, outputStem, outputDirectory, cancellationToken)", "source.ReadBytes()");
        return dispatch;
    }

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

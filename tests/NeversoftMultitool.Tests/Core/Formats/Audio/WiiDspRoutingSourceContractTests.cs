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

        // Explore > Assets plays a DSP stream from its source under the lease, before the converted-WAV fallback.
        var prepare = NormalizeWhitespace(Method(ReadSource("App/Tabs/Files/FilesAudioPlayback.cs"),
            "internal async Task<PreparedMediaInput> PrepareAsync("));
        var direct = Between(prepare,
            "else if (item is AudioFileEntry { AudioFormat: \"DSP\", AudioNotice: null } dsp &&",
            "// A game profile the VAG reader does not know");
        Assert.Contains("DspPlaybackPreparation.TryPrepareAsync(dsp.Source, dsp.FileName, dsp.Size, token), token)",
            direct);
        Assert.Contains("path = prepared.FilePath;", direct);
        Assert.DoesNotContain("ReadBytes", direct);
        Assert.DoesNotContain("CancellationToken.None", direct);
        AssertBefore(prepare, direct, "AudioConverterTabOperations.ConvertForPreview(");
        var native = Between(prepare, "token.ThrowIfCancellationRequested(); var owner", "catch (Exception error)");
        Assert.Contains("var owner = prepared is null ? new MediaInputOwner(sourceLease)" +
                        " : new MediaInputOwner(prepared, sourceLease);", native);
        AssertBefore(native, "new MediaInputOwner(prepared, sourceLease)", "prepared = null;");
        AssertBefore(native, "prepared = null;", "sourceLease = null;");
        AssertBefore(native, "sourceLease = null;",
            "return await WindowsFirstMediaInput.CreateAsync(new MediaDecoderInput(path, name), owner, decoders, token);");
        var failure = prepare[prepare.LastIndexOf("catch (Exception error)", StringComparison.Ordinal)..];
        AssertBefore(failure, "await RetainFailedAsync(error, prepared, sourceLease);", "throw;");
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

    /// <summary>Checks loose and archive DSP metadata bypass byte probing.</summary>
    [Fact]
    public void GuiRowsAndDuration_AvoidPhysicalDspByteReads()
    {
        // Explore > Assets makes the DSP row from the streamed probe's metadata, with no byte read; a header whose
        // sample count reads "FSB3" is not taken as DSP, as in the Audio view's scan.
        var admission = ReadSource("App/Tabs/Files/FilesAudioAdmission.cs");
        var unnamed = Method(admission, "private static Candidate? AdmitUnnamed(");
        AssertBefore(unnamed, "WiiDspAudio.ProbeSource(source, token) is { } dsp",
            "AudioConverterTabOperations.CanUseDspScanMetadata(dsp)");
        Assert.Contains("new Candidate { Dsp = dsp, StandardPrepared = true, Duration = dsp.DurationSeconds }",
            unnamed);
        Assert.DoesNotContain("ReadBytes", unnamed);
        var row = Between(Method(admission, "private static AudioFileEntry CreateRow("),
            "if (candidate.Dsp is not null)", "var extension =");
        Assert.Contains("AudioFormat = \"DSP\",", row);
        Assert.Contains("StandardMetadataPrepared = true,", row);
        Assert.Contains("DurationSeconds = candidate.Duration,", row);
        var admittedMetadata = Method(ReadSource("App/Tabs/AudioConverterTabOperations.cs"),
            "internal static bool CanUseDspScanMetadata(");
        Assert.Contains("return metadata is not null && metadata.SampleCount != BinaryPrimitives.ReadInt32BigEndian(\"FSB3\"u8);",
            admittedMetadata);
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

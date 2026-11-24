namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Wiring contracts only: the App target is not executed by portable tests.
///     Process lifetime, staged publication and adapter behavior have separate tests.
///     Mobile/WMA/PSS/VID1 encoders are deliberately outside this cancellation claim.
/// </summary>
public sealed class CompressedAudioCancellationSourceContractTests
{
    /// <summary>Original loose and archived bank routes retain the same metadata cancellation token.</summary>
    [Fact]
    public void GuiBankEnumeration_ForwardsTheExistingLifetimeTokenToLooseAndArchiveProbes()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var enumerate = Method(operations, "public static List<AudioSampleEntry> EnumerateChildren(");
        Assert.Contains("ThawXmaBank.Probe(xmaPath, cancellationToken)", enumerate);
        Assert.Contains("ThawXmaBank.ProbeSource(parent.Source, parent.FileName, cancellationToken)", enumerate);
        Assert.Contains("Fsb3AudioBank.Probe(path, cancellationToken)", enumerate);
        Assert.Contains("Fsb3AudioBank.Probe(parent.Source, cancellationToken)", enumerate);
        Assert.Contains("EnumerateChildren(parent, parent.Source.ReadBytes(), cancellationToken)", enumerate);
        var bytes = Method(operations, "internal static List<AudioSampleEntry> EnumerateChildren(");
        Assert.Contains("CancellationToken cancellationToken = default", bytes);
        Assert.Contains("Fsb3AudioBank.Probe(data, cancellationToken)", bytes);
    }

    /// <summary>Ordinary error translation still checks cancellation after filters exclude retained failures.</summary>
    [Fact]
    public void AdapterFailureTranslation_RechecksCancellationBeforeReturningOrdinaryErrors()
    {
        foreach (var path in new[]
                 {
                     "Core/Formats/Audio/At3Decoder.cs", "Core/Formats/Audio/LatePlatformAudio.cs",
                     "Core/Formats/Audio/Thps4PcDeeAudio.cs", "Core/Formats/Audio/Thps4PcSmoAudio.cs",
                     "Core/Formats/Audio/PsmfAudioExtractor.cs", "CLI/AudioCommand.cs"
                 })
        {
            var source = ReadSource(path);
            // PSMF's retained conversion failure is translated after capture; its two direct
            // demux error boundaries still throw cancellation before returning ordinary errors.
            var start = path.EndsWith("PsmfAudioExtractor.cs", StringComparison.Ordinal)
                ? "catch (Exception ex) when (ex is not OperationCanceledException)"
                : "catch (Exception ex) when (ex is not OperationCanceledException";
            const string body = "\n        {\n";
            var count = 0;
            for (var index = source.IndexOf(start, StringComparison.Ordinal);
                 index >= 0;
                 index = source.IndexOf(start, index + start.Length, StringComparison.Ordinal))
            {
                var opening = source.IndexOf(body, index, StringComparison.Ordinal);
                Assert.True(opening > index, path);
                Assert.StartsWith("            cancellationToken.ThrowIfCancellationRequested();",
                    source[(opening + body.Length)..], StringComparison.Ordinal);
                count++;
            }

            Assert.True(count > 0, path);
        }
    }

    /// <summary>GUI source and prepared conversion routes forward their original job token.</summary>
    [Fact]
    public void GuiBatch_ForwardsItsExistingTokenToAllCompressedConverters()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var batch = Method(operations, "public static AudioConvertResult ConvertFile(");
        // Raw uncued banks, source-backed routes and prepared payload fallback each dispatch once.
        Assert.Equal(3, AssertTokenOnEveryCall(batch, "ConvertResolved("));
        // Cued VAB/KAT banks stream through the SFX source extractor (4d9bea10), so the
        // prepared payload fallback is a plain return instead of a switch arm.
        Assert.Contains("return ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions, payload: data,",
            batch);
        Assert.Equal(1, AssertTokenOnEveryCall(batch, "SfxSourceExtractor.ExtractBankToWav("));
        AssertGuiOperationForwarding(operations);
        AssertCompressedOperationTokens();
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", batch);
        Assert.Contains("NokiaOtaOutputProtection.Preflight([source]", batch);
        Assert.Contains("ConvertN64Rom(entry, outputDir, outputStem, cancellationToken)", batch);
        var payload = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult ConvertPayload(");
        Assert.Contains("\"SEQ\" => SeqExtractor.ConvertToWav(request.Source, data, stem, output, cancellationToken)", payload);
    }

    /// <summary>Preview preparation and each original bank sample route retain cancellation forwarding.</summary>
    [Fact]
    public void GuiPreview_ForwardsTokensThroughFilesAndLooseOrArchiveBankSamples()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var preview = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("ConvertFilePreview(parent, conversionDir, midiOptions, cancellationToken)", preview);
        Assert.Contains("ConvertSamplePreview(sample, conversionDir, vabSampleRate, cancellationToken)", preview);
        var file = Method(operations, "private static string? ConvertFilePreview(");
        Assert.Equal(4, AssertTokenOnEveryCall(file, "ConvertResolved("));
        Assert.Contains("ConvertResolved(parent, tempDir, stem, payload: data, cancellationToken: cancellationToken)", file);
        foreach (var format in new[] { "DEE", "SMO", "PMF", "PS3 MP3", "PS3 FSB3", "XMA1", "AT3" })
        {
            Assert.Contains("\"" + format + "\"", file);
        }
        AssertGuiOperationForwarding(operations);
        AssertCompressedOperationTokens();

        var sample = Method(operations, "private static string? ConvertSamplePreview(");
        // File-backed bank samples use the shared operation route with their original index and token.
        Assert.Equal(3, AssertTokenOnEveryCall(sample, "ConvertResolved("));
        Assert.Contains("bankSampleIndex: sample.SampleIndex, cancellationToken: cancellationToken", sample);
        Assert.Contains("parentEntry.AudioFormat is \"FSB3\" or \"THAW XMA\"", sample);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", sample);
        Assert.DoesNotContain("catch", sample);
        Assert.DoesNotContain("catch", file);
    }

    /// <summary>CLI routes retain cancellation, original source identity and retirement-aware error handling.</summary>
    [Fact]
    public void Cli_ForwardsTokensToBanksAdaptersAndBothAtracStemPaths()
    {
        var cli = ReadSource("CLI/AudioCommand.cs");
        // Execute admits the captured catalog and delegates discovery and conversion to ExecuteCore (a8c316ac).
        Assert.Contains("return ExecuteCore(input, output, verbose, sampleRate, midiOptions, CliHelp.Catalog, cancellationToken);",
            Method(cli, "internal static int Execute("));
        Assert.Contains("SelectNamedCandidatePaths(allFiles, cancellationToken)",
            Method(cli, "private static int ExecuteCore("));
        var candidates = Method(cli, "internal static string[] SelectNamedCandidatePaths(");
        Assert.Contains("CancellationToken cancellationToken = default", candidates);
        foreach (var type in new[] { "LatePlatformAudio", "Thps4PcDeeAudio", "Thps4PcSmoAudio", "PsmfAudioExtractor" })
        {
            Assert.Contains(type + ".Probe(path, cancellationToken)", candidates);
        }

        Assert.Contains(
            ".Where(path =>\n            {\n                cancellationToken.ThrowIfCancellationRequested();",
            candidates);
        var convert = Method(cli, "private static AudioConvertResult ConvertFile(");
        // SMAF, MIDI, mobile, physical, standard, same-stem legacy, SEQ, renamed VID,
        // renamed streamed formats and prepared legacy fallback retain the original token.
        Assert.Equal(10, AssertTokenOnEveryCall(convert, "ConvertResolved("));
        Assert.Contains("if (outputStem.Equals(legacyStem, StringComparison.Ordinal))", convert);
        Assert.Contains("ConvertResolved(file, format, outputStem, outputDirectory, sampleRate, midiOptions,\n" +
                        "                    cancellationToken: cancellationToken)", convert);
        Assert.Contains("ConvertResolved(file, format, outputStem, outputDirectory, sampleRate, midiOptions,\n" +
                        "                    data, cancellationToken: cancellationToken)", convert);
        Assert.Contains("\".at3\" => \"AT3\"", cli);
        var resolved = Method(cli, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("new AudioConversionRequest(new FileSystemAssetSource(file), Path.GetFileName(file), format,",
            resolved);
        // The extensionless SPU route added RequireCompleteVagInput to the same request (db51b813).
        Assert.Contains("outputDirectory, outputStem, effectiveRate, midiOptions)" +
            " { Payload = payload, RequireCompleteVagInput = requireCompleteVagInput };", NormalizeWhitespace(resolved));
        Assert.Contains("AudioConversionOperations.Execute(request, cancellationToken)", resolved);
        var operation = AssertCompressedOperationTokens();
        var physical = Method(operation, "private static AudioConvertResult? ConvertPhysical(");
        Assert.Contains("if (!stem.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal))\n" +
                        "        {\n            return null;", physical);
        Assert.Contains("\"AT3\" => At3Decoder.ConvertToWav(path, output, cancellationToken)", physical);
        Assert.Contains("\"AT3\" => At3Decoder.ConvertToWav(data, outputStem, outputDirectory, cancellationToken)",
            ReadSource("Core/Formats/Audio/HandheldAudioFormatSupport.cs"));
        Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException", convert);
        Assert.Contains("&& ex.Data[PendingRetirementDataKey] is null)", convert);
        Assert.Contains("return ExecuteWithInputRetirement(() => AudioConversionOperations.Execute(request, cancellationToken));",
            resolved);
        Assert.DoesNotContain("catch (Exception ex)\n", convert);
        var execute = Method(cli, "private static int ExecuteCore(");
        Assert.Contains("new AudioCommandConversionOperation(static (request, token) => ConvertFile(", execute);
        Assert.Contains("request.OutputDirectory, request.SampleRate, request.MidiOptions, token)))", execute);
        Assert.Contains("operation.ExecuteAsync(batch, cancellationToken).GetAwaiter().GetResult();", execute);
    }

    [Fact]
    public void HandheldDispatcher_ReflectsAtracAndDspCancellationWithoutChangingNdsRouting()
    {
        var source = ReadSource("Core/Formats/Audio/HandheldAudioFormatSupport.cs");
        Assert.Contains("\"AT3\" => At3Decoder.ConvertToWav(data, outputStem, outputDirectory, cancellationToken)",
            source);
        Assert.Contains("NdsAudioDecoder.ConvertToWav(data, outputStem, outputDirectory)", source);
        Assert.Contains("\"DSP\" => WiiDspAudio.ConvertToWav(data, outputStem, outputDirectory, cancellationToken)",
            source);
        Assert.Contains("_ => null", source);
    }

    [Fact]
    public void At3Window_ObservesCancellationDuringScanCropAndBeforeReplacingItsPrivateStage()
    {
        var source = ReadSource("Core/Formats/Audio/At3RiffPlaybackWindow.cs");
        Assert.Contains(
            "while (input.Position < input.Length)\n        {\n            cancellationToken.ThrowIfCancellationRequested();",
            source);
        Assert.Contains("transcoder(input, output, out error, cancellationToken)", source);
        Assert.Contains("XmaRiffAudio.IsPcm16WaveFile(output, SampleRate, Channels, cancellationToken)", source);
        Assert.Contains("TrimStagedWave(output, cancellationToken)", source);
        Assert.Contains(
            "while (remaining > 0)\n                {\n                    cancellationToken.ThrowIfCancellationRequested();",
            source);
        Assert.Contains(
            "cancellationToken.ThrowIfCancellationRequested();\n            File.Move(trimmedPath, stagedPath, true);",
            source);
        Assert.Contains("if (File.Exists(trimmedPath))", source);
    }

    /// <summary>PMF packet/frame passes retain cancellation and prepared OMA ownership preserves original failures.</summary>
    [Fact]
    public void PmfDemux_ObservesCancellationPerPacketFrameAndCopyAndCleansScratchOwnership()
    {
        var source = ReadSource("Core/Formats/Audio/PsmfAudioExtractor.cs");
        var packets = Method(source, "private static bool TryRead(");
        Assert.Contains(
            "while (stream.Position < streamEnd)\n            {\n                cancellationToken.ThrowIfCancellationRequested();",
            packets);
        Assert.Equal(1, AssertTokenOnEveryCall(packets, "elementaryStream.Append("));
        var frames = Method(ReadSource("Core/Formats/Audio/PsmfAudioFrameAccumulator.cs"),
            "internal void Append(");
        Assert.Contains(
            "while (!payload.IsEmpty)\n        {\n            cancellationToken.ThrowIfCancellationRequested();",
            frames);
        var copy = Method(source, "internal static PsmfAudioProbeResult WriteOma(");
        Assert.Equal(2, AssertTokenOnEveryCall(copy, "TryRead("));

        var preparation = Method(source, "internal static PsmfPreparedAudio? PrepareAudio(");
        Assert.Contains("var owner = new TransactionalTemporaryFile(path);", preparation);
        Assert.Equal(1, AssertTokenOnEveryCall(preparation, "WriteOma("));
        Assert.Contains("new PsmfPreparedAudio(path, metadata, owner)", preparation);
        Assert.Contains("catch (Exception failure)\n        {\n            _ = RetireOma(owner, path, failure, null);\n" +
                        "            throw;", preparation);
        var sourceConversion = Method(source, "internal static AudioConvertResult ConvertSourceToWav(");
        Assert.Contains("AudioSourceInput.Execute(source, input => ConvertToWav(null, null, input, outputStem,\n" +
                        "            outputDirectory, transcoder, cancellationToken), cancellationToken)", sourceConversion);

        var conversion = Method(source,
            "private static AudioConvertResult ConvertToWav(string? inputPath, byte[]? inputData, Stream? inputStream,");
        Assert.Equal(3, AssertTokenOnEveryCall(conversion, "PrepareAudio("));
        Assert.Contains("failure = RetireOma(prepared, prepared.PreparedPath, failure, result);", conversion);
        Assert.Contains("failure = cancellationToken.IsCancellationRequested\n" +
                        "                ? AudioProcessRetirement.TranslateCancellation(ex, cancellationToken)\n" +
                        "                : ex;", conversion);
        Assert.Contains("ExceptionDispatchInfo.Capture(failure).Throw();", conversion);
        Assert.Contains("transcoder ?? StrictFfmpegAudioConverter.RunFfmpegWithXError, cancellationToken", conversion);
    }

    /// <summary>Checks GUI dispatch through the existing registry and unchanged portable converter.</summary>
    /// <param name="operations">The application operation-helper source.</param>
    private static void AssertGuiOperationForwarding(string operations)
    {
        var resolved = Method(operations, "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,", resolved);
        Assert.Contains("outputDirectory, outputStem, sampleRate, midiOptions)", resolved);
        Assert.Contains("Payload = payload,", resolved);
        Assert.Contains("BankSampleIndex = bankSampleIndex", resolved);
        Assert.Contains("int? bankSampleIndex = null", resolved);
        Assert.Contains("AudioConversionOperations.Execute(request, cancellationToken)", resolved);
        Assert.DoesNotContain("catch", resolved);
        var dispatcher = Method(ReadSource("Core/Formats/Audio/AudioConversionOperations.cs"),
            "internal static AudioConvertResult Execute(");
        Assert.Contains("return registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>(format.Id, request,\n" +
                        "                cancellationToken).GetAwaiter().GetResult();", dispatcher);
        Assert.Contains("return AudioConversionOperation.Execute(request, cancellationToken);", dispatcher);
        var registered = Method(ReadSource("Core/Formats/Audio/AudioFormatConversionOperation.cs"),
            "public Task<AudioConvertResult> ExecuteAsync(");
        Assert.Contains("return _operation.ExecuteAsync(request, cancellationToken);", registered);
    }

    /// <summary>Checks original physical, prepared and shared dispatcher cancellation wiring.</summary>
    /// <returns>The portable converter source used for additional route assertions.</returns>
    private static string AssertCompressedOperationTokens()
    {
        var operation = ReadSource("Core/Formats/Audio/AudioConversionOperation.cs");
        var execute = Method(operation, "internal static AudioConvertResult Execute(");
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", execute);
        Assert.Equal(1, AssertTokenOnEveryCall(execute, "Convert("));
        var convert = Method(operation, "private static AudioConvertResult Convert(");
        Assert.Contains("var source = request.Source;", convert);
        Assert.Contains("if (request.Payload is null && source.FileSystemPath is { } path\n" +
                        "            && ConvertPhysical(request, path, cancellationToken) is { } physical)", convert);
        Assert.Contains("var data = request.Payload ?? source.ReadBytes();\n" +
                        "        cancellationToken.ThrowIfCancellationRequested();", convert);
        AssertTokenOnEveryCall(convert, "ThawXmaBank.ConvertToWav(");
        Assert.Contains("source.TryReadCompanion(ThawXmaBank.GetCompanionIndexName(request.FileName));\n" +
                        "            cancellationToken.ThrowIfCancellationRequested();", convert);
        AssertTokenOnEveryCall(convert, "HandheldAudioFormatSupport.ConvertToWav(");
        Assert.Contains("ConvertPayload(request, data, cancellationToken)", convert);
        var physical = Method(operation, "private static AudioConvertResult? ConvertPhysical(");
        var payload = Method(operation, "private static AudioConvertResult ConvertPayload(");
        Assert.Equal(1, AssertTokenOnEveryCall(physical, "ThawXmaBank.ConvertToWav("));
        foreach (var type in new[]
                 {
                     "Fsb3AudioBank", "Thps4PcDeeAudio", "Thps4PcSmoAudio",
                     "PsmfAudioExtractor", "LatePlatformAudio"
                 })
        {
            Assert.Equal(1, AssertTokenOnEveryCall(physical, type + ".ConvertToWav("));
            Assert.Equal(1, AssertTokenOnEveryCall(payload, type + ".ConvertToWav("));
        }
        Assert.DoesNotContain("catch", operation);
        return operation;
    }

    /// <summary>Normalizes whitespace while retaining exact identifiers, arguments and control-flow tokens.</summary>
    /// <param name="source">The already bounded method or branch to compare.</param>
    /// <returns>The same tokens separated by single spaces where whitespace existed.</returns>
    private static string NormalizeWhitespace(string source) =>
        string.Join(' ', source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static int AssertTokenOnEveryCall(string source, string call)
    {
        var count = 0;
        for (var start = source.IndexOf(call, StringComparison.Ordinal);
             start >= 0;
             start = source.IndexOf(call, start + call.Length, StringComparison.Ordinal))
        {
            var depth = 1;
            var end = start + call.Length;
            for (; end < source.Length && depth > 0; end++)
            {
                if (source[end] == '(')
                {
                    depth++;
                }

                if (source[end] == ')')
                {
                    depth--;
                }
            }

            Assert.Equal(0, depth);
            var arguments = source[(start + call.Length)..(end - 1)];
            var tokenArgument = arguments[(arguments.LastIndexOf(',') + 1)..].Trim();
            Assert.True(tokenArgument is "cancellationToken" or "cancellationToken: cancellationToken",
                $"Expected the caller's cancellation token on {call}, found '{tokenArgument}'.");
            count++;
        }

        Assert.True(count > 0, $"No call found for {call}");
        return count;
    }

    private static string Method(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, declaration);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, declaration);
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

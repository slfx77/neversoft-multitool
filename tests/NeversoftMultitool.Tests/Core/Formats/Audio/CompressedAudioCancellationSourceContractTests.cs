namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Wiring contracts only: the App target is not executed by portable tests.
///     Process lifetime, staged publication and adapter behavior have separate tests.
///     Mobile/WMA/PSS/VID1 encoders are deliberately outside this cancellation claim.
/// </summary>
public sealed class CompressedAudioCancellationSourceContractTests
{
    [Fact]
    public void GuiBankEnumeration_ForwardsTheExistingLifetimeTokenToLooseAndArchiveProbes()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var enumerate = Method(operations, "public static List<AudioSampleEntry> EnumerateChildren(");
        Assert.Contains("ThawXmaBank.Probe(xmaPath, cancellationToken)", enumerate);
        Assert.Contains("ThawXmaBank.Probe(wadData, indexData, cancellationToken)", enumerate);
        Assert.Contains("Fsb3AudioBank.Probe(path, cancellationToken)", enumerate);
        Assert.Contains("EnumerateChildren(parent, parent.Source.ReadBytes(), cancellationToken)", enumerate);
        var bytes = Method(operations, "internal static List<AudioSampleEntry> EnumerateChildren(");
        Assert.Contains("CancellationToken cancellationToken = default", bytes);
        Assert.Contains("Fsb3AudioBank.Probe(data, cancellationToken)", bytes);
    }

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
            const string start = "catch (Exception ex) when (ex is not OperationCanceledException)\n        {\n";
            var count = 0;
            for (var index = source.IndexOf(start, StringComparison.Ordinal);
                 index >= 0;
                 index = source.IndexOf(start, index + start.Length, StringComparison.Ordinal))
            {
                Assert.StartsWith("            cancellationToken.ThrowIfCancellationRequested();",
                    source[(index + start.Length)..], StringComparison.Ordinal);
                count++;
            }

            Assert.True(count > 0, path);
        }
    }

    [Fact]
    public void GuiBatch_ForwardsItsExistingTokenToAllCompressedConverters()
    {
        var batch = Method(ReadSource("App/Tabs/AudioConverterTabOperations.cs"),
            "public static AudioConvertResult ConvertFile(");
        foreach (var type in new[]
                 {
                     "ThawXmaBank", "Fsb3AudioBank", "Thps4PcDeeAudio", "Thps4PcSmoAudio",
                     "PsmfAudioExtractor", "LatePlatformAudio", "HandheldAudioFormatSupport"
                 })
        {
            AssertTokenOnEveryCall(batch, type + ".ConvertToWav(");
        }

        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", batch);
        Assert.Contains("NokiaOtaOutputProtection.Preflight([source]", batch);
        Assert.Contains("ConvertN64Rom(entry, outputDir, outputStem, cancellationToken)", batch);
        Assert.Contains("ConvertSeqSong(entry, data, outputStem, outputDir, cancellationToken)", batch);
    }

    [Fact]
    public void GuiPreview_ForwardsTokensThroughFilesAndLooseOrArchiveBankSamples()
    {
        var operations = ReadSource("App/Tabs/AudioConverterTabOperations.cs");
        var preview = Method(operations, "public static string? ConvertForPreview(");
        Assert.Contains("ConvertFilePreview(parent, conversionDir, cancellationToken, midiOptions)", preview);
        Assert.Contains("ConvertSamplePreview(sample, conversionDir, vabSampleRate, cancellationToken)", preview);
        var file = Method(operations, "private static string? ConvertFilePreview(");
        foreach (var type in new[]
                 {
                     "Thps4PcDeeAudio", "Thps4PcSmoAudio", "PsmfAudioExtractor",
                     "LatePlatformAudio", "HandheldAudioFormatSupport"
                 })
        {
            AssertTokenOnEveryCall(file, type + ".ConvertToWav(");
        }

        var sample = Method(operations, "private static string? ConvertSamplePreview(");
        Assert.Equal(2, AssertTokenOnEveryCall(sample, "ThawXmaBank.ConvertSingleToWav("));
        Assert.Equal(2, AssertTokenOnEveryCall(sample, "Fsb3AudioBank.ConvertSingleToWav("));
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", sample);
        Assert.DoesNotContain("catch", sample);
        Assert.DoesNotContain("catch", file);
    }

    [Fact]
    public void Cli_ForwardsTokensToBanksAdaptersAndBothAtracStemPaths()
    {
        var cli = ReadSource("CLI/AudioCommand.cs");
        Assert.Contains("SelectNamedCandidatePaths(allFiles, cancellationToken)",
            Method(cli, "internal static int Execute("));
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
        foreach (var type in new[]
                 {
                     "ThawXmaBank", "Fsb3AudioBank", "Thps4PcDeeAudio", "Thps4PcSmoAudio",
                     "PsmfAudioExtractor", "LatePlatformAudio", "At3Decoder"
                 })
        {
            AssertTokenOnEveryCall(convert, type + ".ConvertToWav(");
        }

        Assert.Contains("At3Decoder.ConvertToWav(file, outputDirectory, cancellationToken)", convert);
        Assert.Contains("At3Decoder.ConvertToWav(data, outputStem, outputDirectory, cancellationToken)", convert);
        Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException)", convert);
        Assert.DoesNotContain("catch (Exception ex)\n", convert);
        Assert.Contains(
            "cancellationToken: cancellationToken,\n                midiOptions: midiOptions);\n            cancellationToken.ThrowIfCancellationRequested();",
            Method(cli, "internal static int Execute("));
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

    [Fact]
    public void PmfDemux_ObservesCancellationPerPacketFrameAndCopyAndCleansScratchOwnership()
    {
        var source = ReadSource("Core/Formats/Audio/PsmfAudioExtractor.cs");
        Assert.Contains(
            "while (stream.Position < streamEnd)\n            {\n                cancellationToken.ThrowIfCancellationRequested();",
            source);
        Assert.Contains(
            "for (var offset = 0; offset < elementaryStream.Length; offset += frameSize)\n        {\n            cancellationToken.ThrowIfCancellationRequested();",
            source);
        Assert.Contains(
            "for (var offset = 0; offset < audio.FrameBodies.Length;)\n            {\n                cancellationToken.ThrowIfCancellationRequested();",
            source);
        Assert.Contains("foreach (var scratch in privateStreams.Values)", source);
        Assert.Contains("TryDeleteFile(omaPath)", source);
        Assert.DoesNotContain("catch (Exception ex)\n", source);
        Assert.Contains("transcoder ?? StrictFfmpegAudioConverter.RunFfmpegWithXError, cancellationToken", source);
    }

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
            var arguments = source[(start + call.Length)..(end - 1)].TrimEnd();
            Assert.EndsWith(", cancellationToken", arguments, StringComparison.Ordinal);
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

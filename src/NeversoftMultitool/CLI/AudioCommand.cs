using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class AudioCommand
{
    /// <summary>Retains the projected process and input owner when the CLI's explicit retirement retry fails.</summary>
    internal const string PendingRetirementDataKey = "AudioCommand.PendingRetirement";

    /// <summary>Retains the independent retirement failure without replacing the original conversion exception.</summary>
    internal const string RetirementCleanupDataKey = "AudioCommand.RetirementCleanupFailure";

    private static readonly string[] SupportedExtensions =
    [
        ".adx", ".xa", ".vab", ".kat", ".sfx", ".seq", ".vag", ".pcm", ".snd", ".dee", ".smo", ".pss", ".pmf", ".vid",
        ".fsb",
        ..HandheldAudioFormatSupport.Extensions,
        ..StandardAudioFormatSupport.Extensions,
        // PSP ATRAC3/ATRAC3plus, and the Wii builds' VID1 audio-only movies,
        // which ship misnamed .ogg (their PAYLOAD really is Ogg Vorbis, so the
        // name is honest one level down). Both routed 2026-08-26.
        ".ogg", ".amr", ".kvag", ".mp3", ".ott", ".mid", ".midi", ".mmf", ".smaf"
    ];

    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description =
                "Path to directory containing supported audio files, including Nokia OTA tones, Zodiac KVAG, N-Gage Ogg DAT, AMR, THAW XMA DAT/WAD pairs, FSB3 banks, THPS4 PC DEE/SMO, PSP PMF soundtracks, late .wav.ps3/.wav.xen, and extensionless Wii DSP-ADPCM (.ott, .adx, .xa, .vab, .vag, .kvag, .amr, .kat, .sfx, .pcm, .snd, .dee, .smo, .pss, .pmf, .vid, .fsb, .fsb.ps3, .fsb.xen, .wav.ps3, .wav.xen, .at3, .ogg, .dat, .swav, .strm, .hwas, .wav, .wma)"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output directory for converted WAV files",
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = "Enable verbose output"
        };
        var sampleRateOption = new Option<int>("-r", "--sample-rate")
        {
            Description = "Sample rate override for VAB (default: 11025) / VAG (default: 22050)",
            DefaultValueFactory = _ => 0
        };

        var command = new Command(
            "audio",
            "Convert Neversoft, THPS4 PC DEE/SMO, PSP PMF, late PS3/X360, THAW XMA/FSB3, handheld (including Wii DSP), MIDI, SMAF, WAV, and WMA audio files to WAV");
        var midiLibrary = new Option<string?>("--midi-library")
        { Description = "FluidSynth 2.x native library for MIDI audition (defaults to saved Settings path)" };
        var midiFont = new Option<string?>("--midi-soundfont")
        { Description = "SoundFont instrument bank for MIDI audition (defaults to saved Settings path)" };
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(sampleRateOption);
        command.Options.Add(midiLibrary);
        command.Options.Add(midiFont);

        command.SetAction((parseResult, cancellationToken) =>
            Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                parseResult.GetValue(verboseOption),
                parseResult.GetValue(sampleRateOption),
                cancellationToken: cancellationToken, midiOptions: new MidiRenderOptions(
                    parseResult.GetValue(midiLibrary) ?? MidiRenderOptions.FromSettings().LibraryPath,
                    parseResult.GetValue(midiFont) ?? MidiRenderOptions.FromSettings().SoundFontPath))));

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        int sampleRate,
        MidiRenderOptions? midiOptions = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        var allFiles = Directory.GetFiles(input);
        var audioFiles = SelectNamedCandidatePaths(allFiles, cancellationToken).ToList();

        // Probe extensionless files for Nintendo DSP-ADPCM first, then the
        // older raw SPU-ADPCM family. The Wii format has a complete header and
        // exact payload identity, so it must win before the permissive raw gate.
        var extensionlessFiles = allFiles
            .Where(f => string.IsNullOrEmpty(Path.GetExtension(f)))
            .Where(file => IsSupportedHeaderlessAudio(file, cancellationToken))
            .ToList();
        audioFiles.AddRange(extensionlessFiles);

        if (audioFiles.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No supported audio files found in the specified directory.[/]");
            return 0;
        }

        var outputStems = AudioOutputStemPlanner.Plan(audioFiles
            .Select(file => new AudioOutputStemInput(
                Path.GetFileName(file),
                Path.GetRelativePath(input, file)))
            .ToArray());

        midiOptions ??= MidiRenderOptions.FromSettings();
        var midiOutputs = audioFiles.Select((file, index) => (file, index))
            .Where(item => MidiAudio.IsCandidate(item.file))
            .SelectMany(item => new[]
            {
                Path.Combine(output, outputStems[item.index] + ".wav"),
                Path.Combine(output, outputStems[item.index] + ".json")
            }).ToArray();
        if (midiOutputs.Length > 0)
        {
            try
            {
                MidiAudio.Preflight(allFiles.Select(file => new FileSystemAssetSource(file)), midiOutputs, midiOptions,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                           or ArgumentException)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
                return 1;
            }
        }

        var smafOutputs = audioFiles.Select((file, index) => (file, index))
            .Where(item => SmafAudio.IsCandidate(item.file))
            .SelectMany(item => new[]
            {
                Path.Combine(output, outputStems[item.index] + ".wav"),
                Path.Combine(output, outputStems[item.index] + ".json")
            }).ToArray();
        if (smafOutputs.Length > 0)
        {
            try
            {
                SmafAudio.Preflight(allFiles.Select(file => new FileSystemAssetSource(file)), smafOutputs,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                           or ArgumentException)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
                return 1;
            }
        }

        // Tone export must not replace another original in a same-directory batch.
        var toneOutputs = audioFiles.Select((file, index) => (file, index))
            .Where(item => NokiaOtaOutputProtection.IsCandidate(item.file))
            .Select(item => Path.Combine(output, outputStems[item.index] + ".wav")).ToArray();
        if (toneOutputs.Length != 0)
        {
            try
            {
                NokiaOtaOutputProtection.Preflight(allFiles.Select(file => new FileSystemAssetSource(file)),
                    toneOutputs, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
                return 1;
            }
        }

        Directory.CreateDirectory(output);
        if (extensionlessFiles.Count > 0)
        {
            AnsiConsole.MarkupLine(
                $"Found [green]{audioFiles.Count}[/] audio file(s) " +
                $"({extensionlessFiles.Count} detected as headerless audio)");
        }
        else
        {
            AnsiConsole.MarkupLine($"Found [green]{audioFiles.Count}[/] audio file(s)");
        }

        var stopwatch = Stopwatch.StartNew();
        var totalConverted = 0;
        var totalSamples = 0;
        var failed = 0;
        var skipped = 0;
        var finalObserverCompleted = false;

        var operation = new SequentialOperation<AudioCommandConversionRequest, AudioConvertResult>(
            new AudioCommandConversionOperation(static (request, token) => ConvertFile(
                request.InputPath, ConversionExtension(request.InputPath), request.OutputStem,
                request.OutputDirectory, request.SampleRate, request.MidiOptions, token)));
        var requests = audioFiles.Select((file, index) => new AudioCommandConversionRequest(
            file, outputStems[index], output, sampleRate, midiOptions));
        var batch = new SequentialOperationRequest<AudioCommandConversionRequest, AudioConvertResult>(requests,
            completed: item =>
        {
            var filename = Path.GetFileName(item.Input.InputPath);
            var result = item.Result;

            if (result.Success)
            {
                totalConverted++;
                totalSamples += result.SamplesWritten;
            }
            else if (result.Skipped)
            {
                // Structurally not the format its extension claims — counted, but not an error.
                skipped++;
            }
            else
            {
                failed++;
            }

            if (verbose)
            {
                ReportFile(filename, result);
            }

            if (result.Notice != null)
            {
                AnsiConsole.MarkupLine($"  {Markup.Escape(filename)}: {Markup.Escape(result.Notice)}");
            }
            finalObserverCompleted = item.Index == audioFiles.Count - 1;
        });
        // These CLI handlers complete synchronously; observe faults without wrapping their original exceptions.
        try
        {
            operation.ExecuteAsync(batch, cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException error) when (finalObserverCompleted
            && cancellationToken.IsCancellationRequested && error.CancellationToken == cancellationToken)
        {
            // The legacy loop had no check after its final observer. Only the runner's extra final check can
            // reach here: handler and observer exceptions occur before finalObserverCompleted is published.
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(
            $"Converted [green]{totalConverted}[/]/{audioFiles.Count} files " +
            $"({totalSamples} WAV files, {failed} failed) in {stopwatch.Elapsed.TotalSeconds:F2}s" +
            (skipped == 0 ? string.Empty : $" ([yellow]{skipped} not this format[/])"));

        return failed == 0 ? 0 : 1;
    }

    private static void ReportFile(string filename, AudioConvertResult result)
    {
        var detail = result switch
        {
            { Success: true, SamplesWritten: > 1 } => $"[green]{result.SamplesWritten} samples[/]",
            { Success: true } => "[green]OK[/]",
            { Skipped: true } =>
                $"[yellow]{Markup.Escape(result.ErrorMessage ?? "Not this format")}[/]",
            _ => $"[red]{Markup.Escape(result.ErrorMessage ?? "Unknown error")}[/]"
        };

        AnsiConsole.MarkupLine($"  {Markup.Escape(filename)}: {detail}");
    }

    /// <summary>Preserves CLI classification, defaults and failure boundaries before invoking common conversion.</summary>
    /// <param name="file">The original filesystem input selected by CLI discovery.</param>
    /// <param name="extension">The existing compound-name-aware routing extension.</param>
    /// <param name="outputStem">The complete batch's planned stem.</param>
    /// <param name="outputDirectory">The preflighted output directory.</param>
    /// <param name="sampleRate">The command's original rate option; VAB alone normalizes zero to 11025.</param>
    /// <param name="midiOptions">Captured MIDI rendering settings.</param>
    /// <param name="cancellationToken">The command's existing cancellation token.</param>
    /// <returns>The original decoder result without changing command reporting or exit calculations.</returns>
    private static AudioConvertResult ConvertFile(
        string file,
        string extension,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        MidiRenderOptions midiOptions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SmafAudio.IsCandidate(file))
        {
            return ConvertResolved(file, "SMAF", outputStem, outputDirectory, sampleRate, midiOptions,
                cancellationToken: cancellationToken);
        }

        if (MidiAudio.IsCandidate(file))
        {
            return ConvertResolved(file, "MIDI", outputStem, outputDirectory, sampleRate, midiOptions,
                cancellationToken: cancellationToken);
        }

        if (MobileAudioFormatSupport.NeedsContentProbe(file))
        {
            try
            {
                var completePayload = false;
                MobileAudioFormatSupport.Info? streamedInfo = null;
                var data = ExecuteWithInputRetirement(() => MobileAudioFormatSupport.ReadContentProbeData(
                    file, out completePayload, out streamedInfo, cancellationToken));
                string? format;
                if (ZodiacSoundBank.HasSupportedFileName(file))
                {
                    format = "Zodiac SFX";
                }
                else if (KvagAudio.HasMagic(data))
                {
                    format = "KVAG";
                }
                else if (extension == ".ott" || NokiaOtaAudio.HasMagic(data))
                {
                    format = "OTA";
                }
                else
                {
                    format = streamedInfo?.Format ?? MobileFormat(data, extension);
                }
                if (format != null)
                {
                    return ConvertResolved(file, format, outputStem, outputDirectory, sampleRate, midiOptions,
                        completePayload ? data : null, cancellationToken: cancellationToken);
                }
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                       && ex.Data[PendingRetirementDataKey] is null)
            {
                return new AudioConvertResult { ErrorMessage = ex.Message };
            }

            if (extension is ".amr" or ".kvag" or ".dat")
            {
                return new AudioConvertResult { ErrorMessage = "Invalid or unsupported mobile audio" };
            }
        }

        var physicalFormat = extension switch
        {
            ".xmawad" => "THAW XMA",
            ".lateaudio" => "Late platform",
            ".fsb" => "FSB3",
            ".dee" => "DEE",
            ".smo" => "SMO",
            ".pmf" => "PMF",
            _ => null
        };
        if (physicalFormat != null)
        {
            return ConvertResolved(file, physicalFormat, outputStem, outputDirectory, sampleRate, midiOptions,
                cancellationToken: cancellationToken);
        }

        if (extension.Length == 0)
        {
            return ConvertHeaderlessAudio(file, outputStem, outputDirectory, sampleRate, cancellationToken);
        }

        var standardFormat = StandardAudioFormatSupport.DetectFormat(extension);
        if (standardFormat != null)
        {
            try
            {
                return ConvertResolved(file, standardFormat, outputStem, outputDirectory, sampleRate, midiOptions,
                    cancellationToken: cancellationToken);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                       && ex.Data[PendingRetirementDataKey] is null)
            {
                return new AudioConvertResult { ErrorMessage = ex.Message };
            }
        }

        var legacyStem = Path.GetFileNameWithoutExtension(file);
        if (outputStem.Equals(legacyStem, StringComparison.Ordinal))
        {
            if (extension == ".sfx")
            {
                return SfxExtractor.ExtractToWav(file, outputDirectory, cancellationToken);
            }
            if (extension is ".vid" or ".ogg")
            {
                return ConvertVid1Audio(file, outputStem, outputDirectory, cancellationToken);
            }
            var format = LegacyConversionFormat(extension);
            return format is null
                ? new AudioConvertResult { ErrorMessage = "Unsupported format" }
                : ConvertResolved(file, format, outputStem, outputDirectory, sampleRate, midiOptions,
                    cancellationToken: cancellationToken);
        }

        if (extension == ".sfx")
        {
            return SfxExtractor.ExtractToWav(file, outputStem, outputDirectory, cancellationToken);
        }
        if (extension == ".seq")
        {
            // CLI SEQ pairing remains path-based even when the output stem is disambiguated.
            return ConvertResolved(file, "SEQ", outputStem, outputDirectory, sampleRate, midiOptions,
                cancellationToken: cancellationToken);
        }

        try
        {
            if (extension is ".vid" or ".ogg")
            {
                // Keep read failures in this branch's failure boundary instead of the legacy magic probe's skip boundary.
                bool isVid1;
                using (var input = File.OpenRead(file))
                {
                    isVid1 = HasVid1Magic(input);
                }
                return isVid1
                    ? ConvertResolved(file, "VID", outputStem, outputDirectory, 0,
                        cancellationToken: cancellationToken)
                    : NotVid1();
            }
            if (extension is ".adx" or ".at3" or ".kat" or ".pcm" or ".pss" or ".snd" or ".vag" or ".xa"
                or ".swav" or ".strm" or ".hwas")
            {
                return ConvertResolved(file, LegacyConversionFormat(extension)!, outputStem, outputDirectory,
                    sampleRate, midiOptions, cancellationToken: cancellationToken);
            }

            var data = File.ReadAllBytes(file);
            var format = LegacyConversionFormat(extension);
            return format is null
                ? new AudioConvertResult { ErrorMessage = "Unsupported format" }
                : ConvertResolved(file, format, outputStem, outputDirectory, sampleRate, midiOptions,
                    data, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
                                   && ex.Data[PendingRetirementDataKey] is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Maps only the CLI's existing legacy extensions without admitting additional GUI formats.</summary>
    /// <param name="extension">The normalized extension already selected by CLI discovery.</param>
    /// <returns>The common decoder identifier, or null for the existing unsupported result.</returns>
    private static string? LegacyConversionFormat(string extension) => extension switch
    {
        ".adx" => "ADX", ".xa" => "XA", ".vab" => "VAB", ".vag" => "VAG", ".pcm" => "PCM",
        ".swav" => "SWAV", ".strm" => "STRM", ".hwas" => "HWAS", ".snd" => "SND", ".dee" => "DEE",
        ".pss" => "PSS", ".at3" => "AT3", ".kat" => "KAT", ".seq" => "SEQ",
        _ => null
    };

    /// <summary>Executes the portable operation with CLI defaults, captured input policy and optional already-read bytes.</summary>
    /// <param name="file">Original physical source, retained for filename-sensitive converters.</param>
    /// <param name="format">The caller-resolved decoder route.</param>
    /// <param name="outputStem">The planned output stem.</param>
    /// <param name="outputDirectory">The preflighted destination.</param>
    /// <param name="sampleRate">CLI rate override; zero becomes 11025 only for VAB.</param>
    /// <param name="midiOptions">Captured MIDI options, unused for other formats.</param>
    /// <param name="payload">Previously classified bytes, or null to preserve physical streaming.</param>
    /// <param name="cancellationToken">The original command token.</param>
    /// <param name="requireCompleteVagInput">Preserves the extensionless SPU branch's complete encoded read and original size cap.</param>
    /// <returns>The existing synchronous operation's result after any marked failed-input retirement has been retried.</returns>
    private static AudioConvertResult ConvertResolved(string file, string format, string outputStem,
        string outputDirectory, int sampleRate, MidiRenderOptions? midiOptions = null, byte[]? payload = null,
        bool requireCompleteVagInput = false, CancellationToken cancellationToken = default)
    {
        var effectiveRate = format == "VAB" && sampleRate <= 0 ? VabExtractor.DefaultSampleRate : sampleRate;
        var request = new AudioConversionRequest(new FileSystemAssetSource(file), Path.GetFileName(file), format,
            outputDirectory, outputStem, effectiveRate, midiOptions)
        {
            Payload = payload,
            RequireCompleteVagInput = requireCompleteVagInput
        };
        return ExecuteWithInputRetirement(() => AudioConversionOperations.Execute(request, cancellationToken));
    }

    /// <summary>Retries a failed conversion's marked process and input retirement before returning control to CLI reporting.</summary>
    /// <typeparam name="TResult">The unchanged result returned by the conversion operation.</typeparam>
    /// <param name="operation">The existing synchronous conversion, including its original cancellation token.</param>
    /// <returns>The operation's original result when conversion succeeds.</returns>
    /// <exception cref="ArgumentNullException">The conversion callback is null.</exception>
    /// <remarks>
    /// Conversion failures retain their original identity and token. A successful retirement retry allows existing
    /// reporting catches to handle that same failure. A failed retry retains its owner and cleanup diagnostics;
    /// enclosing catches must propagate it before the sequential batch can admit another input. Protected original
    /// files are not owned here; only prerequisites already retained by the conversion failure are retired.
    /// </remarks>
    internal static TResult ExecuteWithInputRetirement<TResult>(Func<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            return operation();
        }
        catch (Exception failure)
        {
            var retirement = AudioSourceInput.GetRetirement(failure);
            if (retirement is not null)
            {
                try
                {
                    retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[PendingRetirementDataKey] = retirement;
                    if (!ReferenceEquals(failure, cleanupFailure))
                    {
                        var previous = failure.Data[RetirementCleanupDataKey] as Exception;
                        failure.Data[RetirementCleanupDataKey] = previous is null
                            ? cleanupFailure
                            : new AggregateException(previous, cleanupFailure);
                    }
                }
            }
            throw;
        }
    }

    internal static string[] SelectNamedCandidatePaths(
        IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return paths
            .Where(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ZodiacSoundBank.HasSupportedFileName(path))
                {
                    return true;
                }

                if (LatePlatformAudio.HasSupportedFileName(path))
                {
                    return LatePlatformAudio.Probe(path, cancellationToken) != null;
                }

                if (ThawXmaBank.HasSupportedFileName(path)
                    || Fsb3AudioBank.HasSupportedFileName(path))
                {
                    return true;
                }

                var extension = Path.GetExtension(path).ToLowerInvariant();
                return extension switch
                {
                    ".dat" => ExecuteWithInputRetirement(() => MobileAudioFormatSupport.Probe(path)) != null,
                    ".dee" => Thps4PcDeeAudio.Probe(path, cancellationToken) != null,
                    ".smo" => Thps4PcSmoAudio.Probe(path, cancellationToken) != null,
                    ".pmf" => PsmfAudioExtractor.Probe(path, cancellationToken)?.HasAudio == true,
                    _ => SupportedExtensions.Contains(extension)
                };
            })
            .ToArray();
    }

    private static bool IsSupportedHeaderlessAudio(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (WiiDspAudio.Probe(filePath, cancellationToken) != null)
            {
                return true;
            }

            var probe = VagDecoder.ProbeHeaderlessSource(new FileSystemAssetSource(filePath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return probe != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>Retains DSP-before-SPU classification and its I/O failure boundary for extensionless CLI inputs.</summary>
    /// <param name="filePath">The original extensionless file.</param>
    /// <param name="outputStem">The batch's disambiguated output stem.</param>
    /// <param name="outputDirectory">The captured destination.</param>
    /// <param name="sampleRate">The SPU-only override; DSP retains its authored rate.</param>
    /// <param name="cancellationToken">The existing command token.</param>
    /// <returns>The common decoder result or the existing I/O failure result.</returns>
    private static AudioConvertResult ConvertHeaderlessAudio(
        string filePath,
        string outputStem,
        string outputDirectory,
        int sampleRate,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (WiiDspAudio.Probe(filePath, cancellationToken) != null)
            {
                return ConvertResolved(filePath, "DSP", outputStem, outputDirectory, sampleRate,
                    cancellationToken: cancellationToken);
            }

            return ConvertResolved(filePath, "VAG", outputStem, outputDirectory, sampleRate,
                cancellationToken: cancellationToken, requireCompleteVagInput: true);
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                   && ex.Data[PendingRetirementDataKey] is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    ///     Converts a VID1 movie's audio. The Wii builds name their audio-only
    ///     VID1 movies <c>.ogg</c>, so that extension routes here — but gated on
    ///     the VID1 magic, because a genuine Ogg Vorbis file fed to the VID1
    ///     reader fails hard ("VID1 chunk extends beyond the file") and would
    ///     turn a harmless no-op into a red error for anyone pointing the tool
    ///     at ordinary Vorbis audio. There is no real Ogg Vorbis anywhere in the
    ///     57-build corpus, so the gate only ever protects outside content.
    /// </summary>
    /// <param name="file">The original physical carrier whose magic is checked before conversion.</param>
    /// <param name="outputStem">The unchanged legacy output stem.</param>
    /// <param name="outputDirectory">The captured destination directory.</param>
    /// <param name="cancellationToken">The command's existing token.</param>
    /// <returns>The original skipped result or common VID1 conversion result.</returns>
    private static AudioConvertResult ConvertVid1Audio(string file, string outputStem, string outputDirectory,
        CancellationToken cancellationToken)
    {
        if (!IsVid1(file))
        {
            return NotVid1();
        }

        return ConvertResolved(file, "VID", outputStem, outputDirectory, 0, cancellationToken: cancellationToken);
    }

    /// <summary>Checks physical VID1 magic while retaining the legacy I/O-to-skip behavior.</summary>
    /// <param name="file">The original physical movie path.</param>
    /// <returns>Whether four leading bytes contain VID1 magic; read failures return false.</returns>
    private static bool IsVid1(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return HasVid1Magic(stream);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Reads only the four magic bytes without materializing the encoded movie.</summary>
    /// <param name="input">The borrowed cursor positioned at the movie's beginning.</param>
    /// <returns>Whether all four bytes match VID1; short inputs return false.</returns>
    /// <exception cref="IOException">The input cannot supply its leading bytes.</exception>
    private static bool HasVid1Magic(Stream input)
    {
        Span<byte> magic = stackalloc byte[4];
        return input.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) == magic.Length
               && magic.SequenceEqual("VID1"u8);
    }

    /// <summary>Builds the CLI's unchanged format-mismatch result for a non-VID1 candidate.</summary>
    /// <returns>The skipped result with its existing machine-independent message.</returns>
    private static AudioConvertResult NotVid1()
    {
        return new AudioConvertResult
        {
            Skipped = true,
            ErrorMessage = "Not a VID1 movie"
        };
    }

    /// <summary>
    ///     The banks own whole families of names, so the first bank that claims the
    ///     file decides the route; only an unclaimed file falls back to its own
    ///     extension.
    /// </summary>
    private static string ConversionExtension(string file)
    {
        if (LatePlatformAudio.HasSupportedFileName(file))
        {
            return ".lateaudio";
        }

        if (ThawXmaBank.HasSupportedFileName(file))
        {
            return ".xmawad";
        }

        return Fsb3AudioBank.HasSupportedFileName(file)
            ? ".fsb"
            : Path.GetExtension(file).ToLowerInvariant();
    }

    /// <summary>
    ///     Content wins over the name: a container that states its own magic is
    ///     identified from the bytes, and only then is the extension consulted.
    /// </summary>
    private static string? MobileFormat(byte[] data, string extension)
    {
        if (data.AsSpan().StartsWith("OggS"u8))
        {
            return "OGG";
        }

        if (data.AsSpan().StartsWith("#!AMR"u8))
        {
            return "AMR";
        }

        return extension == ".mp3" ? "MP3" : MobileAudioFormatSupport.Probe(data)?.Format;
    }

}

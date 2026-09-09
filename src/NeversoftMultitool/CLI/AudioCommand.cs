using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Vid1;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class AudioCommand
{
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

        for (var fileIndex = 0; fileIndex < audioFiles.Count; fileIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = audioFiles[fileIndex];
            var filename = Path.GetFileName(file);
            var ext = ConversionExtension(file);
            var result = ConvertFile(
                file,
                ext,
                outputStems[fileIndex],
                output,
                sampleRate,
                cancellationToken: cancellationToken,
                midiOptions: midiOptions);
            cancellationToken.ThrowIfCancellationRequested();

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
            return SmafAudio.ConvertToWav(new FileSystemAssetSource(file), outputStem, outputDirectory,
                cancellationToken);
        }

        if (MidiAudio.IsCandidate(file))
        {
            return MidiAudio.ConvertToWav(new FileSystemAssetSource(file), outputStem, outputDirectory, midiOptions,
                token: cancellationToken);
        }

        if (MobileAudioFormatSupport.NeedsContentProbe(file))
        {
            try
            {
                var data = File.ReadAllBytes(file);
                if (ZodiacSoundBank.HasSupportedFileName(file))
                {
                    return ZodiacSoundBank.ConvertToWav(data, outputStem, outputDirectory);
                }

                if (KvagAudio.HasMagic(data))
                {
                    return KvagAudio.ConvertToWav(data, outputStem, outputDirectory, sampleRate);
                }

                if (extension == ".ott" || NokiaOtaAudio.HasMagic(data))
                {
                    return NokiaOtaAudio.ConvertToWav(data, outputStem, outputDirectory);
                }

                var format = MobileFormat(data, extension);
                if (format != null)
                {
                    return MobileAudioFormatSupport.ConvertToWav(format, data, outputStem, outputDirectory)!;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AudioConvertResult { ErrorMessage = ex.Message };
            }

            if (extension is ".amr" or ".kvag" or ".dat")
            {
                return new AudioConvertResult { ErrorMessage = "Invalid or unsupported mobile audio" };
            }
        }

        if (extension == ".xmawad")
        {
            return ThawXmaBank.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        if (extension == ".lateaudio")
        {
            return LatePlatformAudio.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        if (extension == ".fsb")
        {
            return Fsb3AudioBank.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        if (extension == ".dee")
        {
            return Thps4PcDeeAudio.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        if (extension == ".smo")
        {
            return Thps4PcSmoAudio.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        if (extension == ".pmf")
        {
            return PsmfAudioExtractor.ConvertToWav(file, outputStem, outputDirectory, cancellationToken);
        }

        // Both ordinary and disambiguated output stems must keep physical DSP
        // input streaming and retain its source identity for safe publication.
        if (extension.Length == 0)
        {
            return ConvertHeaderlessAudio(file, outputStem, outputDirectory, sampleRate, cancellationToken);
        }

        var standardFormat = StandardAudioFormatSupport.DetectFormat(extension);
        if (standardFormat != null)
        {
            try
            {
                return StandardAudioFormatSupport.ConvertToWav(
                           standardFormat,
                           File.ReadAllBytes(file),
                           outputStem,
                           outputDirectory)
                       ?? new AudioConvertResult { ErrorMessage = "Unsupported standard audio format" };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AudioConvertResult { ErrorMessage = ex.Message };
            }
        }

        var legacyStem = Path.GetFileNameWithoutExtension(file);
        if (outputStem.Equals(legacyStem, StringComparison.Ordinal))
        {
            return extension switch
            {
                ".adx" => AdxDecoder.ConvertToWav(file, outputDirectory),
                ".xa" => XaDecoder.ConvertToWav(file, outputDirectory),
                ".vab" => VabExtractor.ExtractToWav(
                    file,
                    outputDirectory,
                    sampleRate > 0 ? sampleRate : VabExtractor.DefaultSampleRate),
                ".vag" => VagDecoder.ConvertToWav(file, outputDirectory, sampleRate),
                ".pcm" => XboxPcmDecoder.ConvertToWav(file, outputDirectory),
                // Nintendo Nitro waves: SWAV effects out of the DS GOB container,
                // STRM music out of a cart's SDAT sound archive.
                ".swav" or ".strm" or ".hwas" => NdsAudioDecoder.ConvertToWav(file, outputDirectory),
                ".snd" => Thug2PcSndDecoder.ConvertToWav(file, outputDirectory),
                ".dee" => Thps4PcDeeAudio.ConvertToWav(file, outputDirectory, cancellationToken),
                ".pss" => PssAudioExtractor.ConvertToWav(file, outputDirectory),
                // .ogg here is a VID1 audio-only movie, not Ogg Vorbis at the
                // container level; ConvertVid1Audio gates on the magic so a real
                // Vorbis file is skipped rather than failing the run.
                ".vid" or ".ogg" => ConvertVid1Audio(file, outputDirectory),
                ".at3" => At3Decoder.ConvertToWav(file, outputDirectory, cancellationToken),
                ".kat" => KatExtractor.ExtractToWav(file, outputDirectory),
                ".sfx" => SfxExtractor.ExtractToWav(file, outputDirectory),
                ".seq" => SeqExtractor.ConvertToWav(file, outputDirectory, cancellationToken: cancellationToken),
                _ => new AudioConvertResult { ErrorMessage = "Unsupported format" }
            };
        }

        if (extension == ".sfx")
        {
            return SfxExtractor.ExtractToWav(file, outputStem, outputDirectory);
        }


        // SEQ needs its same-stem sibling VAB, so it converts by path even when
        // the output stem is disambiguated.
        if (extension == ".seq")
        {
            return SeqExtractor.ConvertToWav(file, outputDirectory, outputStem, cancellationToken);
        }

        try
        {
            var data = File.ReadAllBytes(file);
            return extension switch
            {
                ".adx" => AdxDecoder.ConvertToWav(data, outputStem, outputDirectory),
                ".xa" => XaDecoder.ConvertToWav(data, outputStem, outputDirectory),
                ".vab" => VabExtractor.ExtractToWav(
                    data,
                    outputStem,
                    outputDirectory,
                    sampleRate > 0 ? sampleRate : VabExtractor.DefaultSampleRate),
                ".vag" => VagDecoder.ConvertToWav(data, outputStem, outputDirectory, sampleRate),
                ".pcm" => XboxPcmDecoder.ConvertToWav(data, outputStem, outputDirectory),
                ".swav" or ".strm" or ".hwas" => NdsAudioDecoder.ConvertToWav(data, outputStem, outputDirectory),
                ".snd" => Thug2PcSndDecoder.ConvertToWav(data, outputStem, outputDirectory),
                ".dee" => Thps4PcDeeAudio.ConvertToWav(data, outputStem, outputDirectory, cancellationToken),
                ".pss" => PssAudioExtractor.ConvertToWav(data, outputStem, outputDirectory),
                ".vid" or ".ogg" => ConvertVid1Audio(data, outputStem, outputDirectory),
                ".at3" => At3Decoder.ConvertToWav(data, outputStem, outputDirectory, cancellationToken),
                ".kat" => KatExtractor.ExtractToWav(data, outputStem, outputDirectory),
                _ => new AudioConvertResult { ErrorMessage = "Unsupported format" }
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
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
                    ".dat" => MobileAudioFormatSupport.Probe(path) != null,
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

            var data = File.ReadAllBytes(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            return data.Length > 0 && data.Length % 16 == 0 && VagDecoder.Probe(data) != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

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
                return WiiDspAudio.ConvertToWav(filePath, outputStem, outputDirectory, cancellationToken);
            }

            var data = File.ReadAllBytes(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            return VagDecoder.ConvertToWav(data, outputStem, outputDirectory, sampleRate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
    private static AudioConvertResult ConvertVid1Audio(string file, string outputDirectory)
    {
        if (!IsVid1(file))
        {
            return NotVid1();
        }

        return Vid1AudioExtractor.ConvertToWav(file, outputDirectory);
    }

    private static AudioConvertResult ConvertVid1Audio(byte[] data, string outputStem, string outputDirectory)
    {
        if (data.Length < 4 || data[0] != 'V' || data[1] != 'I' || data[2] != 'D' || data[3] != '1')
        {
            return NotVid1();
        }

        return Vid1AudioExtractor.ConvertToWav(data, outputStem, outputDirectory);
    }

    private static bool IsVid1(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4
                   && magic[0] == 'V' && magic[1] == 'I' && magic[2] == 'D' && magic[3] == '1';
        }
        catch (IOException)
        {
            return false;
        }
    }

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

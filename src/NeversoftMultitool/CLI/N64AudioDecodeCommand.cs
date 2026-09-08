using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Decodes one stored mono wave from a validated N64 Sound Tools PTR/WBK
///     pair using ABI1/libultra audio-microcode runtime semantics, or resolves
///     one BFX effect from an audited ROM as a source-derived stereo control
///     render with audited mixer timing, static note pitch, and loop scheduling.
///     An exact cue bank/record may select that same isolated BFX render only
///     when its executable-pinned alias has one static target.
/// </summary>
public static class N64AudioDecodeCommand
{
    public const int MinimumSampleRate = N64RomAudioCatalog.MinimumSampleRate;
    public const int MaximumSampleRate = N64RomAudioCatalog.MaximumSampleRate;

    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = "Path to a Sound Tools PTR file or supported big-endian .z64 ROM"
        };
        var waveOption = new Option<string?>("--wave")
        {
            Description = "Explicit paired WBK path (required for a standalone PTR input)"
        };
        var indexOption = new Option<int?>("--index")
        {
            Description = "Zero-based stored wave index (requires --sample-rate)"
        };
        var effectOption = new Option<int?>("--effect")
        {
            Description =
                "Zero-based BFX effect index from an audited .z64 ROM (derives source-backed mixer/static-pitch/loop metadata)"
        };
        var cueBankOption = new Option<string?>("--cue-bank")
        {
            Description =
                "Exact carved cue-bank source reported by n64-sfx-inspect (requires --cue-index and an audited .z64 ROM)"
        };
        var cueIndexOption = new Option<int?>("--cue-index")
        {
            Description =
                "Zero-based record index within --cue-bank (renders only a single executable-pinned alias target)"
        };
        var sampleRateOption = new Option<int?>("--sample-rate")
        {
            Description =
                "Caller-supplied WAV playback rate in Hz for --index (PTR/WBK contains no rate; policy range 1..192000)"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output PCM16 WAV path (stored waves mono; rendered effects stereo)",
            Required = true
        };

        var command = new Command(
            "n64-audio-decode",
            "Decode a stored N64 Sound Tools wave, or render an audited-ROM BFX effect/fixed cue reference with source-derived controls");
        command.Arguments.Add(inputArgument);
        command.Options.Add(waveOption);
        command.Options.Add(indexOption);
        command.Options.Add(effectOption);
        command.Options.Add(cueBankOption);
        command.Options.Add(cueIndexOption);
        command.Options.Add(sampleRateOption);
        command.Options.Add(outputOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ExecuteSelectionWithCue(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(waveOption),
                parseResult.GetValue(indexOption),
                parseResult.GetValue(effectOption),
                parseResult.GetValue(cueBankOption),
                parseResult.GetValue(cueIndexOption),
                parseResult.GetValue(sampleRateOption),
                parseResult.GetValue(outputOption)!,
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string? wavePath,
        int waveIndex,
        int sampleRate,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        return ExecuteSelection(
            input,
            wavePath,
            waveIndex,
            null,
            sampleRate,
            outputPath,
            cancellationToken);
    }

    internal static int ExecuteSelection(
        string input,
        string? wavePath,
        int? waveIndex,
        int? effectIndex,
        int? sampleRate,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        return ExecuteSelectionWithCue(
            input,
            wavePath,
            waveIndex,
            effectIndex,
            null,
            null,
            sampleRate,
            outputPath,
            cancellationToken);
    }

    internal static int ExecuteSelectionWithCue(
        string input,
        string? wavePath,
        int? waveIndex,
        int? effectIndex,
        string? cueBankSource,
        int? cueIndex,
        int? sampleRate,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] File not found: {Markup.Escape(input)}");
            return 1;
        }

        try
        {
            var hasCueBank = !string.IsNullOrWhiteSpace(cueBankSource);
            if (hasCueBank != cueIndex.HasValue)
            {
                throw new InvalidDataException(
                    "--cue-bank and --cue-index must be supplied together");
            }

            var selectionCount = (waveIndex.HasValue ? 1 : 0) +
                                 (effectIndex.HasValue ? 1 : 0) +
                                 (hasCueBank ? 1 : 0);
            if (selectionCount != 1)
            {
                throw new InvalidDataException(
                    "select exactly one of --index (stored wave), --effect (audited ROM BFX effect), " +
                    "or --cue-bank plus --cue-index (audited ROM cue reference render)");
            }

            if (effectIndex.HasValue || hasCueBank)
            {
                if (!string.IsNullOrWhiteSpace(wavePath))
                {
                    throw new InvalidDataException(
                        $"--wave is not accepted with {(effectIndex.HasValue ? "--effect" : "--cue-bank")}");
                }

                if (sampleRate.HasValue)
                {
                    throw new InvalidDataException(
                        $"--sample-rate is not accepted with " +
                        $"{(effectIndex.HasValue ? "--effect" : "--cue-bank")}; " +
                        "the audited ROM runtime and static BFX pitch determine it");
                }

                return effectIndex.HasValue
                    ? ExecuteEffect(input, effectIndex.Value, outputPath, cancellationToken)
                    : ExecuteCue(
                        input,
                        cueBankSource!,
                        cueIndex!.Value,
                        outputPath,
                        cancellationToken);
            }

            if (!sampleRate.HasValue)
            {
                throw new InvalidDataException(
                    "--index requires --sample-rate because standalone PTR/WBK wave metadata contains no rate");
            }

            if (sampleRate.Value is < MinimumSampleRate or > MaximumSampleRate)
            {
                throw new InvalidDataException(
                    $"WAV playback rate {sampleRate.Value} Hz is outside the CLI policy range " +
                    $"{MinimumSampleRate}..{MaximumSampleRate}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var sources = N64SoundToolsInputResolver.Resolve(input, wavePath);
            cancellationToken.ThrowIfCancellationRequested();
            var bank = N64SoundToolsBank.Parse(sources.PointerData, sources.WaveData);
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)waveIndex!.Value >= (uint)bank.PointerBank.Waves.Count)
            {
                throw new InvalidDataException(
                    $"stored wave index {waveIndex.Value} is outside 0..{bank.PointerBank.Waves.Count - 1}");
            }

            var wave = bank.PointerBank.Waves[waveIndex.Value];
            ValidateWavBounds(wave.WaveLength, sampleRate.Value);
            var encoded = sources.WaveData.AsSpan((int)wave.WaveBase, (int)wave.WaveLength);

            // Pairing, full PTR/WBK validation, index/range checks, output-size
            // preflight, and complete decode all precede destination creation.
            cancellationToken.ThrowIfCancellationRequested();
            var pcm = N64AdpcmDecoder.Decode(encoded, wave.Book);
            cancellationToken.ThrowIfCancellationRequested();
            RejectCanonicalSourcePath(input, wavePath, outputPath);
            WritePcm16Transactionally(
                input,
                wavePath,
                outputPath,
                sampleRate.Value,
                1,
                pcm,
                null,
                cancellationToken);

            AnsiConsole.MarkupLine(
                $"Decoded stored wave [green]{waveIndex.Value}[/] once with N64 ABI1/libultra " +
                "audio-microcode runtime semantics to " +
                $"[green]{pcm.Length}[/] mono PCM16 samples at caller-supplied WAV playback rate " +
                $"[green]{sampleRate.Value} Hz[/]: [green]{Markup.Escape(outputPath)}[/] " +
                "(PTR/WBK supplies no rate; loops, pitch, and cues were not applied)");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException
                                       or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static int ExecuteEffect(
        string input,
        int effectIndex,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var catalog = OpenRomAudioCatalog(input, "--effect", cancellationToken);
        return RenderEffect(
            input,
            catalog,
            catalog.GetEffect(effectIndex, cancellationToken).Id,
            outputPath,
            cancellationToken);
    }

    private static int ExecuteCue(
        string input,
        string cueBankSource,
        int cueIndex,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var catalog = OpenRomAudioCatalog(input, "--cue-bank", cancellationToken);
        if (!catalog.HasPinnedCueMap)
        {
            throw new InvalidDataException(
                catalog.CueMapUnavailableReason ??
                "--cue-bank requires a ROM with an exact executable-pinned cue alias map");
        }

        var entry = catalog.GetCue(cueBankSource, cueIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return RenderEffect(
            input,
            catalog,
            entry.Id,
            outputPath,
            cancellationToken);
    }

    private static N64RomAudioCatalog OpenRomAudioCatalog(
        string input,
        string selectionOption,
        CancellationToken cancellationToken)
    {
        var classification = N64RomArchive.ClassifyRom(input);
        if (classification != "N64 ROM")
        {
            throw new InvalidDataException(classification ??
                                           $"{selectionOption} requires a supported big-endian .z64 ROM, " +
                                           "not a standalone audio file");
        }

        return N64RomAudioCatalog.Open(input, cancellationToken);
    }

    private static int RenderEffect(
        string input,
        N64RomAudioCatalog catalog,
        N64RomAudioEntryId entryId,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var result = catalog.Render(entryId, cancellationToken);
        var effectIndex = result.Entry.EffectIndex!.Value;
        var playback = result.Playback;
        var rendered = result.Rendered;
        var cueReference = result.CueReference;
        N64AudioOutput.WriteRender(result, outputPath, [input], cancellationToken);

        var loopSummary = rendered.Plan.Loop is { } loop
            ? $"infinite {loop.Basis} loop {loop.StartSampleFrame}..{loop.EndSampleFrameExclusive} (exclusive render bounds)"
            : "no output loop";
        var selectionSummary = cueReference == null
            ? $"BFX effect [green]{effectIndex}[/]"
            : $"cue [green]{Markup.Escape(cueReference.CueSource)}[/] record " +
              $"[green]{cueReference.Cue.Index}[/] alias " +
              $"[green]0x{cueReference.Cue.AliasRaw:X8}[/] through fixed BFX effect " +
              $"[green]{effectIndex}[/]";
        var cueSummary = cueReference == null
            ? "cue/handle or later dynamic changes are not applied"
            : cueReference.EffectScaleOverride == 0
                ? $"aliasRaw selected the initial BFX target and the exact zero volumeRaw " +
                  $"set its Sound Tools effect scale to zero; compiled routing flags " +
                  $"0x{cueReference.AliasResolution.RoutingFlagsRaw!.Value:X8}, " +
                  $"{cueReference.UnappliedCueFields}, positional context, handle controls, and " +
                  "later dynamic changes were not applied"
                : $"only aliasRaw selected the initial BFX target; compiled routing flags " +
                  $"0x{cueReference.AliasResolution.RoutingFlagsRaw!.Value:X8}, " +
                  $"{cueReference.UnappliedCueFields}, positional context, handle controls, and " +
                  "later dynamic changes were not applied";
        AnsiConsole.MarkupLine(
            $"Decoded {selectionSummary} via PTR wave " +
            $"[green]{playback.PointerWaveIndex}[/] to " +
            $"[green]{rendered.Plan.OutputSampleFrameCount}[/] stereo PCM16 frames at " +
            $"[green]{playback.NearestWavRateHz} Hz[/] WAV metadata " +
            $"(exact effective rate {playback.EffectiveStoredPcmRateHz:R} Hz; " +
            $"integer representation error {playback.WavRateRepresentationErrorHz:R} Hz), {loopSummary}: " +
            $"[green]{Markup.Escape(outputPath)}[/] " +
            $"({rendered.Plan.Termination}; Sound Tools envelope, intrinsic volume, squared gain, " +
            "N_MICRO linear ramp, and equal-power pan rendered; stored samples were not resampled, " +
            $"the mixer-microframe phase is normalized to effect start, and {cueSummary})");
        return 0;
    }

    internal static Pcm16WavLoop? ResolveWavLoop(N64SoundToolsWaveDescriptor wave)
    {
        ArgumentNullException.ThrowIfNull(wave);
        if (wave.Loop is not { } loop)
        {
            return null;
        }

        if (loop.CountRaw != uint.MaxValue)
        {
            throw new InvalidDataException(
                $"PTR wave {wave.Index} has finite ALADPCM loop count 0x{loop.CountRaw:X8}; " +
                "its RIFF play-count conversion is not proven");
        }

        // Nintendo AL loops use an exclusive end sample; RIFF smpl uses an
        // inclusive end and play count zero means infinite.
        return new Pcm16WavLoop(loop.Start, checked(loop.End - 1), 0);
    }

    internal static void ValidateWavBounds(uint encodedLength, int sampleRate, bool hasLoop = false)
    {
        if (encodedLength % N64AdpcmDecoder.FrameSize != 0)
        {
            throw new InvalidDataException("stored N64 ADPCM length is not an exact frame multiple");
        }

        var frameCount = encodedLength / N64AdpcmDecoder.FrameSize;
        var sampleCount = checked((long)frameCount * N64AdpcmDecoder.SamplesPerFrame);
        var dataSize = checked(sampleCount * sizeof(short));
        var riffSize = checked(36L + dataSize + (hasLoop ? 68L : 0L));
        _ = checked(sampleRate * sizeof(short)); // mono PCM16 byte rate

        if (sampleCount > Array.MaxLength)
        {
            throw new InvalidDataException("decoded sample count exceeds the runtime array limit");
        }

        if (dataSize > Array.MaxLength || dataSize > int.MaxValue || riffSize > int.MaxValue)
        {
            throw new InvalidDataException("decoded mono PCM16 wave exceeds the supported RIFF/array size");
        }
    }

    internal static void ValidateRenderedWavBounds(
        int sampleFrameCount,
        int sampleRate,
        int channels,
        bool hasLoop)
    {
        N64RomAudioCatalog.ValidateRenderedWavBounds(sampleFrameCount, sampleRate, channels, hasLoop);
    }

    private static void RejectCanonicalSourcePath(string input, string? wavePath, string outputPath)
    {
        SourceSafeOutputFile.RejectSourceAliases(outputPath, input, wavePath);
    }

    private static void WritePcm16Transactionally(
        string input,
        string? wavePath,
        string outputPath,
        int sampleRate,
        int channels,
        short[] samples,
        Pcm16WavLoop? loop,
        CancellationToken cancellationToken)
    {
        SourceSafeOutputFile.WriteTransactionally(
            outputPath,
            [input, wavePath],
            temporaryPath => WavWriter.WritePcm16(
                temporaryPath,
                sampleRate,
                channels,
                samples,
                loop),
            cancellationToken);
    }
}

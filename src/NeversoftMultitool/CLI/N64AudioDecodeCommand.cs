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
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.inputArgument.Help")
        };
        var waveOption = new Option<string?>("--wave")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.waveOption.Help")
        };
        var indexOption = new Option<int?>("--index")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.indexOption.Help")
        };
        var effectOption = new Option<int?>("--effect")
        {
            Description =
                CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.effectOption.Help")
        };
        var cueBankOption = new Option<string?>("--cue-bank")
        {
            Description =
                CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.cueBankOption.Help")
        };
        var cueIndexOption = new Option<int?>("--cue-index")
        {
            Description =
                CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.cueIndexOption.Help")
        };
        var sampleRateOption = new Option<int?>("--sample-rate")
        {
            Description =
                CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.sampleRateOption.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.outputOption.Help"),
            Required = true
        };

        var command = new Command(
            "n64-audio-decode",
            CliHelp.Get("CLI.Help.N64AudioDecodeCommand.Create.command.Help"));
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
            using var presentation = CliHelp.Use(strings);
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
        using var presentation = CliHelp.Use(CliHelp.Catalog);

        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.MissingInput",
                Markup.Escape(input)));
            return 1;
        }

        try
        {
            var hasCueBank = !string.IsNullOrWhiteSpace(cueBankSource);
            if (hasCueBank != cueIndex.HasValue)
            {
                throw new InvalidDataException(
                    CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.CuePair"));
            }

            var selectionCount = (waveIndex.HasValue ? 1 : 0) +
                                 (effectIndex.HasValue ? 1 : 0) +
                                 (hasCueBank ? 1 : 0);
            if (selectionCount != 1)
            {
                throw new InvalidDataException(
                    CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.Selection"));
            }

            if (effectIndex.HasValue || hasCueBank)
            {
                if (!string.IsNullOrWhiteSpace(wavePath))
                {
                    throw new InvalidDataException(
                        CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.WaveNotAccepted",
                            effectIndex.HasValue ? "--effect" : "--cue-bank"));
                }

                if (sampleRate.HasValue)
                {
                    throw new InvalidDataException(
                        CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.RateNotAccepted",
                            effectIndex.HasValue ? "--effect" : "--cue-bank"));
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
                    CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.RateRequired"));
            }

            if (sampleRate.Value is < MinimumSampleRate or > MaximumSampleRate)
            {
                throw new InvalidDataException(
                    CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.RateRange",
                        sampleRate.Value, MinimumSampleRate, MaximumSampleRate));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var sources = N64SoundToolsInputResolver.Resolve(input, wavePath);
            cancellationToken.ThrowIfCancellationRequested();
            var bank = N64SoundToolsBank.Parse(sources.PointerData, sources.WaveData);
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)waveIndex!.Value >= (uint)bank.PointerBank.Waves.Count)
            {
                throw new InvalidDataException(
                    CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.WaveRange",
                        waveIndex.Value, bank.PointerBank.Waves.Count - 1));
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
                CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.StoredWaveComplete",
                    waveIndex.Value,
                    pcm.Length,
                    sampleRate.Value,
                    Markup.Escape(outputPath)));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException
                                       or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.Error",
                Markup.Escape(ex.Message)));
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
                CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.PinnedCueMapRequired"));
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
                                           CliHelp.Format(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.RomRequired",
                                               selectionOption));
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
        var result = catalog.PrepareRender(entryId, cancellationToken);
        var effectIndex = result.Entry.EffectIndex!.Value;
        var playback = result.Playback;
        var cueReference = result.CueReference;
        N64AudioOutput.WritePreparedRender(result, outputPath, [input], cancellationToken);

        var loopSummary = result.Plan.Loop is { } loop
            ? CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.InfiniteLoop",
                loop.Basis, loop.StartSampleFrame, loop.EndSampleFrameExclusive)
            : CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.NoOutputLoop");
        var selectionSummary = cueReference == null
            ? CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.EffectSelection", effectIndex)
            : CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.CueSelection",
                Markup.Escape(cueReference.CueSource), cueReference.Cue.Index, cueReference.Cue.AliasRaw, effectIndex);
        var cueSummary = cueReference switch
        {
            null => CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.CueNotApplied"),
            { EffectScaleOverride: 0 } => CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.ZeroVolumeCue",
                cueReference.AliasResolution.RoutingFlagsRaw!.Value, cueReference.UnappliedCueFields),
            _ => CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.FixedTargetCue",
                cueReference.AliasResolution.RoutingFlagsRaw!.Value, cueReference.UnappliedCueFields)
        };
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioDecode.EffectComplete",
                selectionSummary,
                playback.PointerWaveIndex,
                result.Plan.OutputSampleFrameCount,
                playback.NearestWavRateHz,
                playback.EffectiveStoredPcmRateHz,
                playback.WavRateRepresentationErrorHz,
                loopSummary,
                Markup.Escape(outputPath),
                result.Plan.Termination,
                cueSummary));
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

        if (dataSize > Array.MaxLength || riffSize > int.MaxValue)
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

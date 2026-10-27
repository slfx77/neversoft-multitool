using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Audio.Gba;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Extracts the PCM sound samples from a GAX Sound Engine GBA ROM to WAV
///     (the Vicarious Visions Tony Hawk GBA line and other GAX titles). The
///     samples are located from the complete self-validating sparse wave tables;
///     see <see cref="GbaGaxAudio" />.
/// </summary>
public static class GbaGaxCommand
{
    /// <summary>Creates the existing sample command with its original options and inspection-rate default.</summary>
    /// <returns>The command bound to portable sample conversion.</returns>
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GbaGaxCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GbaGaxCommand.Create.outputOption.Help")
        };
        var rateOption = new Option<int>("--rate")
        {
            Description = CliHelp.Get("CLI.Help.GbaGaxCommand.Create.rateOption.Help"),
            DefaultValueFactory = _ => GbaGaxAudio.DefaultSampleRate
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.GbaGaxCommand.Create.verboseOption.Help") };

        var command = new Command("gba-audio", CliHelp.Get("CLI.Help.GbaGaxCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(rateOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(rateOption),
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });
        return command;
    }

    /// <summary>Discovers stored waves and publishes each sample through the registered bounded GAX operation.</summary>
    /// <param name="input">The original physical ROM path.</param>
    /// <param name="outputDir">The explicit destination, or null for the established per-ROM default.</param>
    /// <param name="rate">The positive inspection playback rate used in each sample WAV header.</param>
    /// <param name="verbose">Whether to print the original wave-set and sample details.</param>
    /// <param name="cancellationToken">Cancels before samples and during bounded writing/publication.</param>
    /// <returns>One for missing, unreadable, unrecognized or wave-set-free input; otherwise zero.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The explicit rate is nonpositive when a sample is reached.</exception>
    /// <exception cref="OperationCanceledException">Rendering or staged publication is canceled.</exception>
    /// <remarks>Original structural and writer failures propagate. Completed samples remain after a later failure.</remarks>
    internal static int Execute(
        string input, string? outputDir, int rate, bool verbose, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.FileNotFound", Markup.Escape(input)));
            return 1;
        }

        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(input);
        }
        catch (IOException ex)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }

        var banner = GbaGaxAudio.GetVersionBanner(rom);
        if (banner == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaGax.InvalidInput"));
            return 1;
        }

        AnsiConsole.MarkupLine($"[blue]{Markup.Escape(banner)}[/]");
        var waveSets = GbaGaxAudio.FindWaveSets(rom);
        if (waveSets.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaGax.InvalidInput2"));
            return 1;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaGax.Found", waveSets.Count, waveSets.Sum(set => set.Samples.Count)));

        var dir = outputDir ?? Path.Combine("TestOutput", Path.GetFileNameWithoutExtension(input) + "-gax");
        Directory.CreateDirectory(dir);
        var written = 0;
        var source = new FileSystemAssetSource(input);
        foreach (var waveSet in waveSets)
        {
            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  bank {waveSet.Index:D2} at 0x{waveSet.TableOffset:X}: "
                    + $"{waveSet.Samples.Count}/{waveSet.SlotCount} populated slots, {waveSet.Encoding}");
            }

            GbaGaxBatchOperation.Execute(waveSet.Samples.Count, (index, token) =>
            {
                var sample = waveSet.Samples[index];
                ValidateSampleRate(rate);
                var stem = GbaGaxCatalog.SampleName(waveSet.Index, sample.Index);
                var entry = new GbaGaxEntry(GbaGaxEntryKind.Sample, written, -1, waveSet.Index, sample.Index,
                    stem, waveSet.Encoding.ToString(), rate, sample.Size, null);
                return AudioConversionOperations.Execute(
                    new AudioConversionRequest(source, Path.GetFileName(input), "GAX", dir, stem)
                    {
                        Payload = rom,
                        GaxEntry = entry,
                        GaxWaveSets = waveSets,
                        SampleRate = rate
                    }, token);
            }, (index, result) =>
            {
                if (!result.Success)
                {
                    return;
                }
                written++;
                if (verbose)
                {
                    var sample = waveSet.Samples[index];
                    var fileName = GbaGaxCatalog.SampleName(waveSet.Index, sample.Index) + ".wav";
                    AnsiConsole.MarkupLine(
                        $"    {fileName}  0x{sample.Address:X8}  {sample.Size} bytes");
                }
            }, cancellationToken);
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaGax.Completed", written, Markup.Escape(dir)));
        return 0;
    }

    /// <summary>Retains the sample writer's positive-rate failure and original parameter identity.</summary>
    /// <param name="sampleRate">The explicit sample playback rate.</param>
    /// <exception cref="ArgumentOutOfRangeException">The rate is zero or negative.</exception>
    private static void ValidateSampleRate(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
    }

}

using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Audio.Gba;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Renders the sequenced music from a GAX Sound Engine GBA ROM to WAV. The note
///     sequence, instruments and PCM waves are decoded by <see cref="GbaGaxMusic" />
///     and <see cref="GaxRenderer" />.
/// </summary>
public static class GbaMusicCommand
{
    /// <summary>Creates the existing GAX music command with unchanged arguments and defaults.</summary>
    /// <returns>The command bound to portable song conversion.</returns>
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GbaMusicCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GbaMusicCommand.Create.outputOption.Help")
        };
        var songOption = new Option<int>("--song")
        {
            Description = CliHelp.Get("CLI.Help.GbaMusicCommand.Create.songOption.Help"),
            DefaultValueFactory = _ => -1
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.GbaMusicCommand.Create.verboseOption.Help") };

        var command = new Command("gba-music", CliHelp.Get("CLI.Help.GbaMusicCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(songOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(songOption),
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });
        return command;
    }

    /// <summary>Discovers songs and converts each selected row through the shared-backed portable audio operation.</summary>
    /// <param name="input">The original physical ROM path.</param>
    /// <param name="outputDir">The explicit destination, or null for the established per-ROM default.</param>
    /// <param name="song">One song index, or a negative value to render every discovered song.</param>
    /// <param name="verbose">Whether to print original song-header, rate and duration details.</param>
    /// <param name="cancellationToken">Cancels before songs and during bounded synthesis/publication.</param>
    /// <returns>One for missing/unreadable/non-GAX input; otherwise the established zero exit code.</returns>
    /// <exception cref="OperationCanceledException">Synthesis or staged publication was canceled.</exception>
    /// <remarks>Original structural and writer failures propagate. Completed songs remain when a later song fails.</remarks>
    internal static int Execute(
        string input, string? outputDir, int song, bool verbose,
        CancellationToken cancellationToken = default)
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

        var banner = GbaGaxMusic.GetBanner(rom);
        if (banner == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaMusic.InvalidInput"));
            return 1;
        }

        AnsiConsole.MarkupLine($"[blue]{Markup.Escape(banner)}[/]");
        var headers = GbaGaxMusic.FindSongHeaders(rom);
        if (headers.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaMusic.EmptyInput"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaMusic.Found", headers.Count));
        var dir = outputDir ?? Path.Combine("TestOutput", Path.GetFileNameWithoutExtension(input) + "-gax-music");
        Directory.CreateDirectory(dir);

        var rendered = 0;
        var source = new FileSystemAssetSource(input);
        var selected = Enumerable.Range(0, headers.Count).Where(index => song < 0 || index == song).ToArray();
        GbaGaxBatchOperation.Execute(selected.Length, (index, token) =>
        {
            var i = selected[index];
            var entry = new GbaGaxEntry(GbaGaxEntryKind.Song, i, i, -1, -1,
                GbaGaxCatalog.SongName(i), string.Empty, 0, 0, null);
            return AudioConversionOperations.Execute(
                new AudioConversionRequest(source, Path.GetFileName(input), "GAX", dir, entry.Name)
                {
                    Payload = rom,
                    GaxEntry = entry,
                    GaxSongHeaders = headers
                }, token);
        }, (index, result) =>
        {
            if (!result.Success)
            {
                return;
            }

            var sampleRate = result.OutputSampleRate ??
                throw new InvalidOperationException("The GAX song operation did not report its output rate.");
            var frames = result.PcmFrameCount ??
                throw new InvalidOperationException("The GAX song operation did not report its frame count.");
            rendered++;
            if (verbose)
            {
                var i = selected[index];
                AnsiConsole.MarkupLine(
                    $"  song_{i:D2}.wav  hdr 0x{headers[i].Address:X8}  {headers[i].ChannelCount} ch  "
                    + $"{headers[i].OrderLength} patterns  {headers[i].Layout}  "
                    + $"{frames / sampleRate}s @ {sampleRate} Hz");
            }
        }, cancellationToken);

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaMusic.Completed", rendered, Markup.Escape(dir)));
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaMusic.Guidance"));
        return 0;
    }
}

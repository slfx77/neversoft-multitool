// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports a selected handset rider clip with its native timing.</summary>
internal static class J2meRiderClipCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = catalog.GetString("CLI.RiderClip.Input") };
        var clip = new Option<int>("--clip")
        {
            Description = catalog.GetString("CLI.RiderClip.Clip"),
            Required = true
        };
        var output = new Option<string>("-o", "--output")
        {
            Description = catalog.GetString("CLI.RiderClip.Output"),
            Required = true
        };
        var mirror = new Option<bool>("--mirror") { Description = catalog.GetString("CLI.RiderClip.Mirror") };
        var command = new Command("rider-clip", catalog.GetString("CLI.RiderClip.Description"));
        command.Arguments.Add(input);
        command.Options.Add(clip);
        command.Options.Add(output);
        command.Options.Add(mirror);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!,
            result.GetValue(clip), result.GetValue(output)!, result.GetValue(mirror), catalog, token)));
        return command;
    }

    private static int Execute(string input, int clip, string output, bool mirror, IStringCatalog catalog,
        CancellationToken token)
    {
        using var scope = CliHelp.Use(catalog);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!input.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || !File.Exists(input))
            {
                throw new InvalidDataException(catalog.GetString("CLI.RiderClip.OriginalRequired"));
            }

            if (!output.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(catalog.GetString("CLI.RiderClip.ZipRequired"));
            }

            IJ2meRiderPoseSource? source = P8RiderThumbnailSource.TryOpen(input, token);
            source ??= PgRiderThumbnailExport.TryOpen(input, token);
            source ??= ThawRiderThumbnailSource.TryOpenJar(input, token);
            if (source is null)
            {
                throw new InvalidDataException(catalog.GetString("CLI.RiderClip.OriginalRequired"));
            }

            var saved = J2meRiderClipExporter.Export(output, source, clip, mirror, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(catalog, "CLI.RiderClip.Saved", saved, Markup.Escape(output)));
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(catalog, "CLI.RiderClip.Failed", Markup.Escape(error.Message)));
            return 1;
        }
    }
}

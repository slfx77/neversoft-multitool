using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8BodyCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.P8BodyCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/p8-sprites",
            Description = CliHelp.Get("CLI.Help.P8BodyCommand.Create.output.Help")
        };
        var command = new Command("p8-sprites",
            CliHelp.Get("CLI.Help.P8BodyCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token));
        });
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var file = P8BodyFile.Read(input, token);
            var sources = SourceSafeOutputFile.PrepareSources([input], token);
            var images = new List<(string Path, int Width, int Height, byte[] Pixels)>();
            foreach (var atlas in file.Data.Atlases)
            {
                if (atlas.FileName != null)
                {
                    images.Add((Path.Combine(output, atlas.FileName), atlas.Width, atlas.Height, atlas.Pixels));
                }

                images.AddRange(atlas.Cells.Select(cell =>
                    (Path.Combine(output, cell.FileName), cell.Width, cell.Height, cell.Pixels)));
            }

            var manifestPath = Path.Combine(output, "body.json");
            foreach (var image in images)
            {
                sources.RejectAliases(image.Path);
            }

            sources.RejectAliases(manifestPath);
            using var source = File.OpenRead(input);
            var hash = Convert.ToHexStringLower(SHA256.HashData(source));
            var manifest = new P8BodyManifest(Path.GetFullPath(input), hash, file.CacheMode, file.Data,
            [
                "Authored atlases and inclusive body-part cells; quarter-turn metadata retains native midpoint-anchor offsets.",
                "Cell stride is integer floor division of atlas width by physical cell count. Unused right-hand atlas pixels are preserved.",
                "Selection metrics and ordered component joint pairs are retained. Joint poses, pose transitions and animation timing are not simulated.",
                "Native rotated-image or rotated-sheet caches are represented by the original cells and rotation metadata. Their internal padding is not an authored crop."
            ]);
            var json = JsonSerializer.Serialize(manifest, P8BodyJsonContext.Default.P8BodyManifest);
            foreach (var image in images)
            {
                token.ThrowIfCancellationRequested();
                SourceSafeOutputFile.WriteTransactionally(image.Path, sources,
                    temporary => ImageWriter.WritePng(temporary, image.Width, image.Height, image.Pixels), token);
            }

            SourceSafeOutputFile.WriteTransactionally(manifestPath, sources,
                temporary => File.WriteAllText(temporary, json), token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Body.Completed", file.Data.Atlases.Count(item => item.EncodedLength != 0), file.Data.Atlases.Sum(item => item.Cells.Count), file.Data.Components.Count));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Body.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}

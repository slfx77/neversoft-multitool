using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PgBodyCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.PgBodyCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/pg-body",
            Description = CliHelp.Get("CLI.Help.PgBodyCommand.Create.output.Help")
        };
        var command = new Command("pg-body",
            CliHelp.Get("CLI.Help.PgBodyCommand.Create.command.Help"));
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
            var file = PgBodyFile.Read(input, token);
            var sources = PrepareSources(input, token);
            var images = new List<(string Path, int Width, int Height, byte[] Pixels)>();
            foreach (var atlas in file.Data.Atlases)
            {
                token.ThrowIfCancellationRequested();
                var directory = Path.Combine(output, "images", $"part_{atlas.Part:D2}", $"variant_{atlas.Variant:D2}");
                if (atlas.EncodedLength != 0)
                {
                    images.Add((Path.Combine(directory, "atlas.png"), atlas.Width, atlas.Height, atlas.Pixels));
                }

                images.AddRange(atlas.Cells.Select(cell => (Path.Combine(directory, $"cell_{cell.Index:D2}.png"),
                    cell.Width, cell.Height, cell.Pixels)));
            }

            var resources = file.Data.Resources.Select(resource => (Resource: resource,
                Path: Path.Combine(output, "resources", $"resource_{resource.ResourceId:D3}.bin"))).ToArray();
            var manifestPath = Path.Combine(output, "body.json");
            foreach (var image in images)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(image.Path);
            }

            foreach (var resource in resources)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(resource.Path);
            }

            sources.RejectAliases(manifestPath);
            var manifest = new PgBodyManifest(1, Path.GetFullPath(input), file.Data.Package, file.Profile!, file.Data,
            [
                "Original PG joint codes, inclusive cells, clip headers/selectors and component orders are retained.",
                "Key order remains authored, including nonmonotonic phases. Undefined phase intervals are not replaced with invented timing.",
                "Clip duration is stored in signed 50 ms units with its signed little-endian speed coefficient. Gameplay speed and graph transitions are not evaluated.",
                "Physical cell count and rotation count are independent; per-variant mirror flags are retained. Original rotation caches are not exported as invented authored frames.",
                "Archive offsets are absolute within the named resource member. Other offsets are relative to their original resource."
            ]);
            var json = JsonSerializer.SerializeToUtf8Bytes(manifest, PgBodyJsonContext.Default.PgBodyManifest);
            if (json.Length > 64 * 1024 * 1024)
            {
                throw new InvalidDataException("PG body manifest exceeds the output byte budget.");
            }

            token.ThrowIfCancellationRequested();
            foreach (var resource in resources)
            {
                SourceSafeOutputFile.WriteTransactionally(resource.Path, sources,
                    path => File.WriteAllBytes(path, resource.Resource.Bytes), token);
            }

            foreach (var image in images)
            {
                SourceSafeOutputFile.WriteTransactionally(image.Path, sources,
                    path => ImageWriter.WritePng(path, image.Width, image.Height, image.Pixels), token);
            }

            SourceSafeOutputFile.WriteTransactionally(manifestPath, sources, path => File.WriteAllBytes(path, json),
                token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgBody.Completed", file.Data.Poses.Count, file.Data.Clips.Count, file.Data.Atlases.Count, file.Data.Atlases.Sum(atlas => atlas.Cells.Count)));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgBody.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static SourceSafeOutputFile.PreparedSources PrepareSources(string input, CancellationToken token)
    {
        var fullInput = Path.GetFullPath(input);
        var originals =
            new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                { fullInput };
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(fullInput)!, "*",
                     SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            originals.Add(path);
            bytes = checked(bytes + new FileInfo(path).Length);
            if (originals.Count > 4096 || bytes > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("Adjacent PG source inventory exceeds its count or byte budget.");
            }
        }

        return SourceSafeOutputFile.PrepareSources(originals, token);
    }
}

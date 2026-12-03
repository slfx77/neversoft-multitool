using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8SceneCommand
{
    private static readonly string[] SceneArtifactNames = ["backdrop.png", "scene.png", "scene.json"];

    private static readonly string[] Limitations =
    [
        "Static front-plane authored scene; skater poses, gameplay events, moving entities and camera tracking are not simulated.",
        "Overview uses nearest sampling on an integer grid. Scale 1 retains the decoded sprite pixels; triangle edge coverage is this tool's integer rasterizer.",
        "Scene coordinates project each layer with the package's native scale at camera zero. A crop is a window on that scene, not a simulated parallax camera movement.",
        "Backdrop colors extend beyond the native viewport for the overview. Environment sprite patterns retain their authored repeat origin.",
        "Repeated logical image offsets remain missing encoded slots. Source-defined procedural slope tiles are exported separately. Path distance is route progress, not the level's horizontal width.",
        "Cached-slope overviews retain the source tile pattern and terrain clips while replacing handset viewport culling with output-canvas clipping."
    ];

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/p8-scene",
            Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.output.Help")
        };
        var level = new Option<int>("--level")
        { DefaultValueFactory = _ => -1, Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.level.Help") };
        var x = new Option<int>("--x")
        { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.x.Help") };
        var y = new Option<int>("--y") { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.y.Help") };
        var width = new Option<int>("--width")
        { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.width.Help") };
        var height = new Option<int>("--height") { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.height.Help") };
        var scale = new Option<int>("--scale")
        {
            DefaultValueFactory = _ => 1,
            Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.scale.Help")
        };
        var eventsOnly = new Option<bool>("--events-only")
        { Description = CliHelp.Get("CLI.Help.P8SceneCommand.Create.eventsOnly.Help") };
        var command = new Command("p8-scene",
            CliHelp.Get("CLI.Help.P8SceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(level);
        command.Options.Add(x);
        command.Options.Add(y);
        command.Options.Add(width);
        command.Options.Add(height);
        command.Options.Add(scale);
        command.Options.Add(eventsOnly);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
                result.GetValue(level), result.GetValue(x), result.GetValue(y), result.GetValue(width),
                result.GetValue(height), result.GetValue(scale), token, result.GetValue(eventsOnly)));
        });
        return command;
    }

    internal static int Execute(string input, string output, int level = -1, int x = 0, int y = 0,
        int width = 0, int height = 0, int scale = 1, CancellationToken token = default, bool eventsOnly = false)
    {
        try
        {
            if (level is < -1 or > 4 || width == 0 != (height == 0) ||
                (width == 0 && (x != 0 || y != 0 || scale != 1)))
            {
                throw new InvalidDataException(
                    "Use a level index from -1 through 4; crop origin/scale requires both width and height.");
            }

            if (eventsOnly && width != 0)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.Mobile.P8Scene.EventsCrop"));
            }

            var file = ReadSource(input, token);
            var selected = file.Levels.Where(item => level == -1 || item.Index == level).ToArray();
            if (eventsOnly)
            {
                var count = P8SceneEventReport.Write(input, output, selected, token);
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Scene.EventsCompleted", count, selected.Length));
                return 0;
            }

            var sources = SourceSafeOutputFile.PrepareSources([input], token);
            var bounds = selected.Select(item => P8SceneRenderer.GetBounds(file, item)).ToArray();
            var views = bounds.Select(bound =>
                width == 0 ? P8SceneRenderer.Overview(bound) : new P8SceneView(x, y, width, height, scale)).ToArray();
            // Validate every render plan and source alias before creating output files.
            for (var index = 0; index < selected.Length; index++)
            {
                P8SceneRenderer.Preflight(file, selected[index], views[index]);
            }

            var destinations = file.Images.Where(item => !item.Missing)
                .Select(image => Path.Combine(output, image.FileName!)).ToList();
            destinations.AddRange(file.GeneratedSlopeImages.Select(image => Path.Combine(output, image.FileName)));
            foreach (var current in selected)
            {
                var directory = Path.Combine(output, $"level_{current.Index:D2}");
                destinations.AddRange(Enumerable.Range(0, 5)
                    .Select(layer => Path.Combine(directory, $"layer_{layer:D2}.png")));
                destinations.AddRange(
                    SceneArtifactNames.Select(name => Path.Combine(directory, name)));
            }

            foreach (var destination in destinations)
            {
                sources.RejectAliases(destination);
            }

            using var sourceStream = File.OpenRead(input);
            var sourceHash = Convert.ToHexStringLower(SHA256.HashData(sourceStream));
            foreach (var image in file.Images.Where(item => !item.Missing))
            {
                token.ThrowIfCancellationRequested();
                Png(Path.Combine(output, image.FileName!), image.Width, image.Height, image.Pixels);
            }

            foreach (var image in file.GeneratedSlopeImages)
            {
                token.ThrowIfCancellationRequested();
                Png(Path.Combine(output, image.FileName), image.Width, image.Height, image.Pixels);
            }

            for (var index = 0; index < selected.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var current = selected[index];
                var view = views[index];
                var rendered = P8SceneRenderer.Render(file, current, view);
                var directory = Path.Combine(output, $"level_{current.Index:D2}");
                Png(Path.Combine(directory, "backdrop.png"), view.Width, view.Height, rendered.Backdrop);
                for (var layer = 0; layer < rendered.Layers.Count; layer++)
                {
                    Png(Path.Combine(directory, $"layer_{layer:D2}.png"), view.Width, view.Height,
                        rendered.Layers[layer]);
                }

                Png(Path.Combine(directory, "scene.png"), view.Width, view.Height, rendered.Composite);
                var manifest = new P8SceneManifest(Path.GetFullPath(input), sourceHash, file.ResourceBase,
                    file.ViewportWidth, file.ViewportHeight, file.Projection, bounds[index], view, file.Scales,
                    file.EnabledLayers,
                    file.ObjectTypes, file.Images, file.Environments[current.Environment], current, Limitations)
                {
                    CachedSlopeCellSize = file.CachedSlopeCellSize,
                    GeneratedSlopeImages = file.GeneratedSlopeImages
                };
                var json = JsonSerializer.Serialize(manifest, P8SceneJsonContext.Default.P8SceneManifest);
                SourceSafeOutputFile.WriteTransactionally(Path.Combine(directory, "scene.json"), sources,
                    temporary => File.WriteAllText(temporary, json), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Scene.Completed", selected.Length, selected.Sum(item => item.Placements.Count), file.Images.Count(item => !item.Missing), file.GeneratedSlopeImages.Count));
            return 0;

            void Png(string destination, int w, int h, byte[] rgba)
            {
                SourceSafeOutputFile.WriteTransactionally(destination,
                    sources, temporary => ImageWriter.WritePng(temporary, w, h, rgba), token);
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Scene.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static P8SceneFile ReadSource(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(input);
        return jar is null ? throw new InvalidDataException("Scene input must be the original P8 JAR.")
            : P8SceneFile.Read(jar, token);
    }
}

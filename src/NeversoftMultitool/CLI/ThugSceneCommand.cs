using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThugSceneCommand
{
    private static readonly string[] Limitations =
    [
        "Authored scene preview with isolated animation updates; gameplay events, physics and native camera tracking are not simulated.",
        "Generated player/object shadows and collision-selected split sprites are not rendered. Raw object flags, parameters and type fields are preserved.",
        "Full-map overview extends the original backdrop's horizontal repeat beyond the native viewport. Objects outside the map remain in the manifest.",
        "Level Pack's unused bg0/bg1 images are not attached: its Screen code removes backdrop loading and drawing."
    ];

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ThugSceneCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.ThugSceneCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput/thug-scene"
        };
        var tick = new Option<int>("--tick")
        { Description = CliHelp.Get("CLI.Help.ThugSceneCommand.Create.tick.Help") };
        var command = new Command("thug-scene",
            CliHelp.Get("CLI.Help.ThugSceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(tick);
        command.SetAction((result, cancellationToken) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(
            Execute(result.GetValue(input)!, result.GetValue(output)!, result.GetValue(tick), cancellationToken));
        });
        return command;
    }

    internal static int Execute(string input, string output, int tick, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Directory.Exists(input) ? Path.Combine(input, "levels.lvl") : input;
            var file = ThugLevelFile.Read(new FileSystemAssetSource(path));
            // Preflight all animation bindings before writing any scene output.
            foreach (var level in file.Levels)
            {
                ThugLevelRenderer.ResolveObjects(file, level, tick);
            }

            foreach (var level in file.Levels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.Combine(output, $"level_{level.Index:D2}");
                var view = new ThugSceneView(0, 0, level.PixelWidth, level.PixelHeight);
                var scene = ThugLevelRenderer.Render(file, level, view, tick);
                ImageWriter.WritePng(Path.Combine(directory, "tiles.png"), view.Width, view.Height, scene.Tiles);
                ImageWriter.WritePng(Path.Combine(directory, "objects.png"), view.Width, view.Height, scene.Objects);
                ImageWriter.WritePng(Path.Combine(directory, "scene.png"), view.Width, view.Height, scene.Composite);
                if (level.Backdrop != null)
                {
                    ImageWriter.WritePng(Path.Combine(directory, "backdrop.png"), view.Width, view.Height,
                        scene.Backdrop);
                }

                var manifest = new ThugSceneManifest(Path.GetFullPath(path), file.IsLevelPack, tick,
                    "Tick 0 is the first Screen.h(int) animation update, initialized from the object constructor. No FPS is encoded.",
                    view, level, file.ObjectTypes, scene.Poses, scene.DrawOrder, Limitations);
                File.WriteAllText(Path.Combine(directory, "scene.json"),
                    JsonSerializer.Serialize(manifest, ThugSceneJsonContext.Default.ThugSceneManifest));
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThugScene.Completed", file.Levels.Count, file.Levels.Sum(level => level.Objects.Count)));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThugScene.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}

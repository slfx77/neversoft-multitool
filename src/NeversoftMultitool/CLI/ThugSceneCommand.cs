using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        var input = new Argument<string>("input") { Description = "THUG Screen levels.lvl, or its resource directory" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory for tile, backdrop, object and composite PNGs plus placement JSON",
            DefaultValueFactory = _ => "TestOutput/thug-scene"
        };
        var tick = new Option<int>("--tick") { Description = "Isolated animation update index, 0–4095; no frame rate is assumed" };
        var command = new Command("thug-scene", "Export THUG/Level Pack J2ME Screen authored level layers and object placements");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(tick);
        command.SetAction((result, cancellationToken) => Task.FromResult(
            Execute(result.GetValue(input)!, result.GetValue(output)!, result.GetValue(tick), cancellationToken)));
        return command;
    }

    internal static int Execute(string input, string output, int tick, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Directory.Exists(input) ? Path.Combine(input, "levels.lvl") : input;
            var file = ThugLevelFile.Read(new FileSystemAssetSource(path));
            // Preflight all animation bindings before writing any scene output.
            foreach (var level in file.Levels) ThugLevelRenderer.ResolveObjects(file, level, tick);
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
                    ImageWriter.WritePng(Path.Combine(directory, "backdrop.png"), view.Width, view.Height, scene.Backdrop);
                var manifest = new ThugSceneManifest(Path.GetFullPath(path), file.IsLevelPack, tick,
                    "Tick 0 is the first Screen.h(int) animation update, initialized from the object constructor. No FPS is encoded.",
                    view, level, file.ObjectTypes, scene.Poses, scene.DrawOrder, Limitations);
                File.WriteAllText(Path.Combine(directory, "scene.json"),
                    JsonSerializer.Serialize(manifest, ThugSceneJsonContext.Default.ThugSceneManifest));
            }
            AnsiConsole.MarkupLine($"Exported [green]{file.Levels.Count}[/] authored level scenes with [green]{file.Levels.Sum(level => level.Objects.Count)}[/] object records. See scene.json for preview limits.");
            return 0;
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]THUG scene export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}

internal sealed record ThugSceneManifest(string Source, bool IsLevelPack, int Tick, string Timing,
    ThugSceneView View, ThugLevel Level, IReadOnlyList<ThugObjectType> ObjectTypes,
    IReadOnlyList<ThugObjectPose> Poses, IReadOnlyList<int> DrawOrder, IReadOnlyList<string> Limitations);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugSceneManifest))]
internal sealed partial class ThugSceneJsonContext : JsonSerializerContext
{
}

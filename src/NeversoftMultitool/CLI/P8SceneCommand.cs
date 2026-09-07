using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8SceneCommand
{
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
        var input = new Argument<string>("input") { Description = "Original Project 8 J2ME JAR with the supported five-level resource family" };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/p8-scene", Description = "PNG layers, logical images and scene metadata output directory" };
        var level = new Option<int>("--level") { DefaultValueFactory = _ => -1, Description = "Level index 0–4, or -1 for every level" };
        var x = new Option<int>("--x") { Description = "Crop origin X in projected scene pixels; requires --width and --height" };
        var y = new Option<int>("--y") { Description = "Crop origin Y in projected scene pixels" };
        var width = new Option<int>("--width") { Description = "Crop output width 1–2048; omit for a full authored-scene overview" };
        var height = new Option<int>("--height") { Description = "Crop output height 1–2048" };
        var scale = new Option<int>("--scale") { DefaultValueFactory = _ => 1, Description = "Integer nearest-sampling step for a crop; 1 retains native pixels" };
        var command = new Command("p8-scene", "Export Project 8 J2ME authored level layers, logical sprites and placement/path metadata");
        command.Arguments.Add(input);
        command.Options.Add(output); command.Options.Add(level); command.Options.Add(x); command.Options.Add(y);
        command.Options.Add(width); command.Options.Add(height); command.Options.Add(scale);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(level), result.GetValue(x), result.GetValue(y), result.GetValue(width), result.GetValue(height), result.GetValue(scale), token)));
        return command;
    }

    internal static int Execute(string input, string output, int level = -1, int x = 0, int y = 0,
        int width = 0, int height = 0, int scale = 1, CancellationToken token = default)
    {
        try
        {
            if (level is < -1 or > 4 || (width == 0) != (height == 0) ||
                (width == 0 && (x != 0 || y != 0 || scale != 1)))
                throw new InvalidDataException("Use a level index from -1 through 4; crop origin/scale requires both width and height.");
            var file = P8SceneFile.Read(input);
            var sources = SourceSafeOutputFile.PrepareSources([input], token);
            var selected = file.Levels.Where(item => level == -1 || item.Index == level).ToArray();
            var bounds = selected.Select(item => P8SceneRenderer.GetBounds(file, item)).ToArray();
            var views = bounds.Select(bound => width == 0 ? P8SceneRenderer.Overview(bound) : new P8SceneView(x, y, width, height, scale)).ToArray();
            // Validate every render plan and source alias before creating output files.
            for (var index = 0; index < selected.Length; index++) P8SceneRenderer.Preflight(file, selected[index], views[index]);
            var destinations = file.Images.Where(item => !item.Missing).Select(image => Path.Combine(output, image.FileName!)).ToList();
            destinations.AddRange(file.GeneratedSlopeImages.Select(image => Path.Combine(output, image.FileName)));
            foreach (var current in selected)
            {
                var directory = Path.Combine(output, $"level_{current.Index:D2}");
                destinations.AddRange(Enumerable.Range(0, 5).Select(layer => Path.Combine(directory, $"layer_{layer:D2}.png")));
                destinations.AddRange(new[] { "backdrop.png", "scene.png", "scene.json" }.Select(name => Path.Combine(directory, name)));
            }
            foreach (var destination in destinations) sources.RejectAliases(destination);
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
                var current = selected[index]; var view = views[index];
                var rendered = P8SceneRenderer.Render(file, current, view);
                var directory = Path.Combine(output, $"level_{current.Index:D2}");
                Png(Path.Combine(directory, "backdrop.png"), view.Width, view.Height, rendered.Backdrop);
                for (var layer = 0; layer < rendered.Layers.Count; layer++)
                    Png(Path.Combine(directory, $"layer_{layer:D2}.png"), view.Width, view.Height, rendered.Layers[layer]);
                Png(Path.Combine(directory, "scene.png"), view.Width, view.Height, rendered.Composite);
                var manifest = new P8SceneManifest(Path.GetFullPath(input), sourceHash, file.ResourceBase,
                    file.ViewportWidth, file.ViewportHeight, file.Projection, bounds[index], view, file.Scales, file.EnabledLayers,
                    file.ObjectTypes, file.Images, file.Environments[current.Environment], current, Limitations)
                { CachedSlopeCellSize = file.CachedSlopeCellSize, GeneratedSlopeImages = file.GeneratedSlopeImages };
                var json = JsonSerializer.Serialize(manifest, P8SceneJsonContext.Default.P8SceneManifest);
                SourceSafeOutputFile.WriteTransactionally(Path.Combine(directory, "scene.json"), sources,
                    temporary => File.WriteAllText(temporary, json), token);
            }
            AnsiConsole.MarkupLine($"Exported [green]{selected.Length}[/] P8 authored scenes, [green]{selected.Sum(item => item.Placements.Count)}[/] placements, [green]{file.Images.Count(item => !item.Missing)}[/] logical images and [green]{file.GeneratedSlopeImages.Count}[/] procedural slope tiles.");
            return 0;

            void Png(string destination, int w, int h, byte[] rgba) => SourceSafeOutputFile.WriteTransactionally(destination,
                sources, temporary => ImageWriter.WritePng(temporary, w, h, rgba), token);
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]P8 scene export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}

internal sealed record P8SceneManifest(string Source, string SourceSha256, int ResourceBase,
    int NativeWidth, int NativeHeight, int Projection, P8SceneBounds Bounds, P8SceneView View,
    IReadOnlyList<P8LayerScale> Scales, IReadOnlyList<bool> EnabledLayers, IReadOnlyList<P8ObjectType> ObjectTypes,
    IReadOnlyList<P8SceneImage> Images, P8Environment Environment, P8Level Level, IReadOnlyList<string> Limitations)
{
    public int CachedSlopeCellSize { get; init; }
    public IReadOnlyList<P8GeneratedSlopeImage> GeneratedSlopeImages { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8SceneManifest))]
internal sealed partial class P8SceneJsonContext : JsonSerializerContext;

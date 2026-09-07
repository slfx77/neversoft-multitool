using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThugSpriteCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "THUG Screen anim.anm, or its resource directory" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory for sprite PNGs, animation tick PNGs and JSON",
            DefaultValueFactory = _ => "TestOutput/thug-sprites"
        };
        var command = new Command("thug-sprites", "Decode THUG/Level Pack J2ME Screen sprites and animation programs");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, cancellationToken) => Task.FromResult(
            Execute(result.GetValue(input)!, result.GetValue(output)!, cancellationToken)));
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Directory.Exists(input) ? Path.Combine(input, "anim.anm") : input;
            var file = ThugSpriteFile.Read(new FileSystemAssetSource(path));
            // Resolve every program before exporting; an unsupported control
            // sequence must not look like a successful partial animation set.
            var animations = Enumerable.Range(0, file.AnimationOffsets.Count)
                .Select(index => file.TraceAnimation(index)).ToArray();
            Directory.CreateDirectory(output);
            var spriteCount = 0;
            foreach (var sprite in file.Sprites)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sprite.Width == 0 || sprite.Height == 0) continue;
                ImageWriter.WritePng(Path.Combine(output, "sprites", $"sprite_{sprite.Index:D3}.png"), sprite.Width, sprite.Height, sprite.Pixels);
                spriteCount++;
            }
            var tickCount = 0;
            foreach (var animation in animations)
            {
                var directory = Path.Combine(output, "animations", $"animation_{animation.Index:D3}");
                Directory.CreateDirectory(directory);
                var canvas = ThugSpriteRenderer.GetCanvas(file, animation);
                foreach (var frame in animation.Frames)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pixels = ThugSpriteRenderer.RenderFrame(file, frame, canvas);
                    ImageWriter.WritePng(Path.Combine(directory, $"tick_{frame.Tick:D4}.png"), canvas.Width, canvas.Height, pixels);
                    tickCount++;
                }
                var manifest = new ThugAnimationManifest(
                    "One frame per Screen.h(int) update; native playback rate is not encoded here.",
                    null, 0, canvas, animation);
                File.WriteAllText(Path.Combine(directory, "animation.json"),
                    JsonSerializer.Serialize(manifest, ThugSpriteJsonContext.Default.ThugAnimationManifest));
            }
            var spritesManifest = new ThugSpriteManifest(Path.GetFullPath(path), file.Sprites, file.AnimationOffsets,
                "Zero-size sprites are retained in this manifest. FC may preserve an unknown caller sprite; those preview ticks are transparent. Gameplay events and camera/depth are not simulated.");
            File.WriteAllText(Path.Combine(output, "sprites.json"),
                JsonSerializer.Serialize(spritesManifest, ThugSpriteJsonContext.Default.ThugSpriteManifest));
            AnsiConsole.MarkupLine($"Exported [green]{spriteCount}[/] sprite PNGs and [green]{animations.Length}[/] animation programs ({tickCount} tick PNGs).");
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]THUG sprite export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}

internal sealed record ThugAnimationManifest(string Timing, int? InitialSprite, byte InitialFlags,
    ThugAnimationCanvas Canvas, ThugAnimation Animation);

internal sealed record ThugSpriteManifest(string Source, IReadOnlyList<ThugSprite> Sprites,
    IReadOnlyList<int> AnimationOffsets, string Notes);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugAnimationManifest))]
[JsonSerializable(typeof(ThugSpriteManifest))]
internal sealed partial class ThugSpriteJsonContext : JsonSerializerContext
{
}

using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThugGameMidletCommand
{
    private const string Timing = "Step 0 is the h.c(int) reset pose. Later steps correspond to successful h.d(int) advances. The accumulator threshold is 25, but its time units and FPS are unresolved.";
    private const string Limitations = "Embedded images and skater animation only. Level metadata and all SEQ words are preserved; object placement, collision, backdrop selection and gameplay are not decoded or simulated.";

    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "THUG GameMIDlet resource directory containing l0.bin–l6.bin, s.box and s.seq" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory for embedded PNGs, preserved metadata, skater sprites and animation steps",
            DefaultValueFactory = _ => "TestOutput/thug-gamemidlet"
        };
        var command = new Command("thug-gamemidlet", "Export THUG GameMIDlet embedded images and directional skater animation");
        var embeddedAudio = new Option<bool>("--embedded-audio")
        {
            Description = "Also reconstruct original Nokia OTT tones from an audited adjacent h.class, with bytecode provenance"
        };
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(embeddedAudio);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token,
            result.GetValue(embeddedAudio))));
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default, bool embeddedAudio = false)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(input)) throw new DirectoryNotFoundException("THUG GameMIDlet resource directory was not found.");
            // Protect every immediate resource, including loose images or an
            // unrelated file that happens to match a generated output name.
            var sources = SourceSafeOutputFile.PrepareSources(Directory.GetFiles(input), token);
            ThugGameMidletEmbeddedAudio? audio = null;
            var audioSource = Path.GetFullPath(Path.Combine(input, "h.class"));
            if (embeddedAudio)
            {
                if (new FileInfo(audioSource).Length > ThugGameMidletEmbeddedAudio.MaximumClassBytes)
                    throw new InvalidDataException("GameMIDlet embedded-audio class exceeds one MiB.");
                audio = ThugGameMidletEmbeddedAudio.Parse(File.ReadAllBytes(audioSource));
            }
            var files = new ThugGameMidletFile[7];
            long inputBytes = 0;
            long decodedPixels = 0;
            for (var index = 0; index < files.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(input, $"l{index}.bin");
                inputBytes += new FileInfo(path).Length;
                if (inputBytes > 64 * 1024 * 1024)
                    throw new InvalidDataException("THUG GameMIDlet input batch exceeds 64 MiB.");
                files[index] = ThugGameMidletFile.Parse(File.ReadAllBytes(path));
                decodedPixels += files[index].Resources.Sum(resource => (long)resource.Width * resource.Height);
                if (decodedPixels > 16 * 1024 * 1024)
                    throw new InvalidDataException("THUG GameMIDlet image batch exceeds sixteen megapixels.");
            }
            var box = File.ReadAllBytes(Path.Combine(input, "s.box"));
            var seq = File.ReadAllBytes(Path.Combine(input, "s.seq"));
            var sprites = ThugGameMidletSpriteFile.Parse(box, seq, files[0]);
            var animations = new List<ThugGameMidletAnimation>();
            long animationPixels = 0;
            var animationSteps = 0;
            for (var index = 0; index < ThugGameMidletSpriteFile.AnimationCount; index++)
            {
                token.ThrowIfCancellationRequested();
                var animation = sprites.TraceAnimation(index);
                var canvas = ThugGameMidletSpriteRenderer.GetCanvas(sprites, animation);
                animationSteps += animation.Steps.Count;
                animationPixels += (long)canvas.Width * canvas.Height * animation.Steps.Count;
                if (animationSteps > 8192 || animationPixels > 16 * 1024 * 1024)
                    throw new InvalidDataException("THUG GameMIDlet animation export exceeds 8192 steps or 64 MiB of RGBA pixels.");
                animations.Add(animation);
            }
            var outputs = new List<(string Path, Action<string> Write)>();
            if (audio != null)
            {
                foreach (var tone in audio.Tones)
                    outputs.Add((Path.Combine(output, "audio", tone.FileName), path => File.WriteAllBytes(path, tone.Bytes)));
                AddJson(Path.Combine(output, "audio", "embedded_tones.json"), JsonSerializer.Serialize(
                    new ThugGameMidletEmbeddedAudioManifest(audioSource, audio,
                        "Exact constant byte arrays recovered statically; no Java code executed. Cue dispatch uses priority 2, Nokia FORMAT_TONE (1), gain 128 and one playback. Handset synthesis timbre is not encoded in these bytes."),
                    ThugGameMidletJsonContext.Default.ThugGameMidletEmbeddedAudioManifest));
            }
            var embeddedCount = 0;
            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                var directory = Path.Combine(output, $"level_{index:D2}_resources");
                outputs.Add((Path.Combine(directory, "level_metadata.bin"), path => File.WriteAllBytes(path, file.Metadata)));
                var names = new Dictionary<int, string>();
                foreach (var resource in file.Resources)
                {
                    if (resource.Png == null) continue;
                    var name = ResourceName(resource);
                    names.Add(resource.Index, name);
                    outputs.Add((Path.Combine(directory, name), path => File.WriteAllBytes(path, resource.Png)));
                    embeddedCount++;
                }
                var manifest = new ThugGameMidletResourceManifest(Path.GetFullPath(Path.Combine(input, $"l{index}.bin")),
                    file, names, "level_metadata.bin", Limitations);
                AddJson(Path.Combine(directory, "resources.json"), JsonSerializer.Serialize(manifest,
                    ThugGameMidletJsonContext.Default.ThugGameMidletResourceManifest));
            }
            foreach (var sprite in sprites.Sprites)
                outputs.Add((Path.Combine(output, "sprites", $"sprite_{sprite.Index:D3}.png"),
                    path => ImageWriter.WritePng(path, sprite.Width, sprite.Height, sprite.Pixels)));
            var stepCount = 0;
            foreach (var animation in animations)
            {
                var directory = Path.Combine(output, "animations", $"animation_{animation.Index:D3}");
                var canvas = ThugGameMidletSpriteRenderer.GetCanvas(sprites, animation);
                foreach (var step in animation.Steps)
                {
                    var pixels = ThugGameMidletSpriteRenderer.RenderStep(sprites, step, canvas);
                    outputs.Add((Path.Combine(directory, $"step_{step.Step:D3}.png"),
                        path => ImageWriter.WritePng(path, canvas.Width, canvas.Height, pixels)));
                    stepCount++;
                }
                AddJson(Path.Combine(directory, "animation.json"), JsonSerializer.Serialize(
                    new ThugGameMidletAnimationManifest(Timing, canvas, animation),
                    ThugGameMidletJsonContext.Default.ThugGameMidletAnimationManifest));
            }
            AddJson(Path.Combine(output, "sprites.json"), JsonSerializer.Serialize(
                new ThugGameMidletSpriteManifest(Path.GetFullPath(input), sprites.Sprites, sprites.Words, Timing, Limitations),
                ThugGameMidletJsonContext.Default.ThugGameMidletSpriteManifest));
            // Preflight every resource, animation, output name and alias before
            // installing the first artifact; retain transactional file writes.
            foreach (var item in outputs) { token.ThrowIfCancellationRequested(); sources.RejectAliases(item.Path); }
            foreach (var item in outputs) SourceSafeOutputFile.WriteTransactionally(item.Path, sources, item.Write, token);
            AnsiConsole.MarkupLine($"Exported [green]{embeddedCount}[/] embedded PNGs, [green]{sprites.Sprites.Count}[/] skater sprites and [green]{animations.Count}[/] directional programs ({stepCount} step PNGs).");
            return 0;

            void AddJson(string path, string json) => outputs.Add((path, temporary => File.WriteAllText(temporary, json)));
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]THUG GameMIDlet export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    internal static string ResourceName(ThugGameMidletResource resource)
    {
        var safe = new string(resource.Name.Take(80).Select(value =>
            char.IsAsciiLetterOrDigit(value) || value is '_' or '-' ? value : '_').ToArray());
        return $"image_{resource.Index:D3}_{safe}.png";
    }
}

internal sealed record ThugGameMidletResourceManifest(string Source, ThugGameMidletFile ResourceFile,
    IReadOnlyDictionary<int, string> ImageFiles, string MetadataFile, string Limitations);
internal sealed record ThugGameMidletAnimationManifest(string Timing, ThugAnimationCanvas Canvas, ThugGameMidletAnimation Animation);
internal sealed record ThugGameMidletSpriteManifest(string Source, IReadOnlyList<ThugGameMidletSprite> Sprites,
    IReadOnlyList<short> SequenceWords, string Timing, string Limitations);
internal sealed record ThugGameMidletEmbeddedAudioManifest(string Source, ThugGameMidletEmbeddedAudio Audio, string Notes);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugGameMidletResourceManifest))]
[JsonSerializable(typeof(ThugGameMidletAnimationManifest))]
[JsonSerializable(typeof(ThugGameMidletSpriteManifest))]
[JsonSerializable(typeof(ThugGameMidletEmbeddedAudioManifest))]
internal sealed partial class ThugGameMidletJsonContext : JsonSerializerContext
{
}

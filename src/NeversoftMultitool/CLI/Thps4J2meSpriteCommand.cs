using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class Thps4J2meSpriteCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "THPS4 J2ME BOX file or its resource directory" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory for sprites, animation frames and metadata",
            DefaultValueFactory = _ => "TestOutput/thps4-j2me-sprites"
        };
        var command = new Command("thps4-j2me-sprites", "Export THPS4 J2ME BOX/SEQ sprites and ordered animation frames");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token)));
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        try
        {
            var paths = Directory.Exists(input)
                ? Directory.GetFiles(input).Where(path => path.EndsWith(".box", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToArray()
                : [input];
            if (paths.Length == 0) throw new InvalidDataException("No THPS4 BOX files were found.");
            var protectedPaths = paths.SelectMany(path =>
            {
                var source = new FileSystemAssetSource(path);
                var stem = Path.GetFileNameWithoutExtension(path);
                return new[] { source.FileSystemPath, source.TryResolveCompanionPath(stem + ".seq"), source.TryResolveCompanionPath(stem + ".png") };
            });
            var sources = SourceSafeOutputFile.PrepareSources(protectedPaths.Where(File.Exists), token);
            var reports = new List<Thps4J2meSpriteReport>();
            var spriteCount = 0;
            var animationCount = 0;
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var stem = Path.GetFileNameWithoutExtension(path);
                Thps4J2meSpriteFile file;
                try { file = Thps4J2meSpriteFile.Read(new FileSystemAssetSource(path)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException)
                {
                    reports.Add(new Thps4J2meSpriteReport(stem, "invalid", 0, 0, ex.Message));
                    AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(stem)}:[/] {Markup.Escape(ex.Message)}");
                    continue;
                }
                var directory = Path.Combine(output, stem);
                foreach (var sprite in file.Sprites)
                {
                    WriteImage(Path.Combine(directory, "sprites", $"sprite_{sprite.Index:D3}.png"), sprite.Width, sprite.Height, sprite.Pixels);
                    spriteCount++;
                }
                var animations = new List<Thps4J2meExportAnimation>();
                foreach (var animation in file.Animations)
                {
                    var canvas = file.GetCanvas(animation);
                    for (var tick = 0; tick < animation.Frames.Count; tick++)
                        WriteImage(Path.Combine(directory, "animations", $"animation_{animation.Index:D3}", $"tick_{tick:D3}.png"),
                            canvas.Width, canvas.Height, file.RenderFrame(animation.Frames[tick], canvas));
                    animations.Add(new Thps4J2meExportAnimation(animation.Index, animation.Frames, canvas));
                    animationCount++;
                }
                var sourceHashes = new Dictionary<string, string>();
                var assetSource = new FileSystemAssetSource(path);
                sourceHashes[stem + ".box"] = Convert.ToHexStringLower(SHA256.HashData(assetSource.ReadBytes()));
                foreach (var extension in new[] { ".seq", ".png" })
                    sourceHashes[stem + extension] = Convert.ToHexStringLower(SHA256.HashData(assetSource.TryReadCompanion(stem + extension)
                        ?? throw new InvalidDataException($"THPS4 J2ME companion {stem + extension} disappeared during export.")));
                var manifest = new Thps4J2meSpriteManifest(Path.GetFullPath(path), sourceHashes, file.CellWidth, file.CellHeight,
                    file.RawStarts, file.Sprites, animations,
                    "One image per authored sequence step; caller-controlled forward/reverse/loop behavior and native timing are not assigned here.",
                    "BOX x/y are draw offsets relative to the object anchor. The fixed viewport translation (30,39), background restoration and gameplay are excluded.");
                WriteText(Path.Combine(directory, "sprites.json"), JsonSerializer.Serialize(manifest, Thps4J2meSpriteJsonContext.Default.Thps4J2meSpriteManifest));
                reports.Add(new Thps4J2meSpriteReport(stem, "exported", file.Sprites.Count, file.Animations.Count, null));
            }
            WriteText(Path.Combine(output, "export.json"), JsonSerializer.Serialize(reports, Thps4J2meSpriteJsonContext.Default.ListThps4J2meSpriteReport));
            var failures = reports.Count(report => report.Status != "exported");
            AnsiConsole.MarkupLine($"Exported [green]{spriteCount}[/] sprites and [green]{animationCount}[/] sequences; [yellow]{failures}[/] invalid sets.");
            return failures == 0 ? 0 : 1;

            void WriteImage(string destination, int width, int height, byte[] pixels) =>
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    temporary => ImageWriter.WritePng(temporary, width, height, pixels), token);
            void WriteText(string destination, string text) =>
                SourceSafeOutputFile.WriteTransactionally(destination, sources, temporary => File.WriteAllText(temporary, text), token);
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]THPS4 J2ME sprite export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}

internal sealed record Thps4J2meExportAnimation(int Index, IReadOnlyList<int> Frames, Thps4J2meCanvas Canvas);
internal sealed record Thps4J2meSpriteManifest(string Source, IReadOnlyDictionary<string, string> SourceSha256,
    int CellWidth, int CellHeight, IReadOnlyList<byte> RawStarts, IReadOnlyList<Thps4J2meSprite> Sprites,
    IReadOnlyList<Thps4J2meExportAnimation> Animations, string Timing, string Notes);
internal sealed record Thps4J2meSpriteReport(string Stem, string Status, int Sprites, int Animations, string? Error);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Thps4J2meSpriteManifest))]
[JsonSerializable(typeof(List<Thps4J2meSpriteReport>))]
internal sealed partial class Thps4J2meSpriteJsonContext : JsonSerializerContext
{
}

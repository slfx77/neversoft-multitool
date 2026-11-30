using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class Thps4J2MeSpriteCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.Thps4J2MeSpriteCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.Thps4J2MeSpriteCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput/thps4-j2me-sprites"
        };
        var command = new Command("thps4-j2me-sprites",
            CliHelp.Get("CLI.Help.Thps4J2MeSpriteCommand.Create.command.Help"));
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
            var path = Path.GetFullPath(input);
            using var jar = File.Exists(path) && Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase)
                ? JarArchiveFileSystem.Open(path)
                : null;
            var boxes = FindBoxes(path, jar);
            if (boxes.Length == 0)
            {
                throw new InvalidDataException("No THPS4 BOX files were found.");
            }

            var protectedPaths = jar is null ? boxes.SelectMany(source =>
            {
                var stem = Path.GetFileNameWithoutExtension(source.EntryName);
                return new[]
                {
                    source.FileSystemPath, source.TryResolveCompanionPath(stem + ".seq"),
                    source.TryResolveCompanionPath(stem + ".png"), source.TryResolveCompanionPath("i.class"),
                    source.TryResolveCompanionPath("j.class")
                };
            }) : [path];
            var sources = SourceSafeOutputFile.PrepareSources(protectedPaths.Where(File.Exists), token);
            var reports = new List<Thps4J2MeSpriteReport>();
            var spriteCount = 0;
            var animationCount = 0;
            foreach (var source in boxes)
            {
                token.ThrowIfCancellationRequested();
                var stem = Path.GetFileNameWithoutExtension(source.EntryName);
                Thps4J2MeSpriteFile file;
                try
                {
                    file = Thps4J2MeSpriteFile.Read(source);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                               or ArgumentException)
                {
                    reports.Add(new Thps4J2MeSpriteReport(stem, "invalid", 0, 0, ex.Message));
                    AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(stem)}:[/] {Markup.Escape(ex.Message)}");
                    continue;
                }

                var directory = Path.Combine(output, stem);
                foreach (var sprite in file.Sprites)
                {
                    if (sprite.Pixels.Length == 0)
                    {
                        // The game's empty clip remains in sprites.json and in every sequence that uses it.
                        continue;
                    }
                    WriteImage(Path.Combine(directory, "sprites", $"sprite_{sprite.Index:D3}.png"), sprite.Width,
                        sprite.Height, sprite.Pixels);
                    spriteCount++;
                }

                var animations = new List<Thps4J2MeExportAnimation>();
                foreach (var animation in file.Animations)
                {
                    var canvas = file.GetCanvas(animation);
                    for (var tick = 0; tick < animation.Frames.Count; tick++)
                    {
                        WriteImage(
                            Path.Combine(directory, "animations", $"animation_{animation.Index:D3}",
                                $"tick_{tick:D3}.png"),
                            canvas.Width, canvas.Height, file.RenderFrame(animation.Frames[tick], canvas));
                    }

                    animations.Add(new Thps4J2MeExportAnimation(animation.Index, animation.Frames, canvas));
                    animationCount++;
                }

                var sourceHashes = new Dictionary<string, string>();
                sourceHashes[stem + ".box"] = Convert.ToHexStringLower(SHA256.HashData(source.ReadBytes()));
                foreach (var extension in new[] { ".seq", ".png" })
                {
                    sourceHashes[stem + extension] = Convert.ToHexStringLower(SHA256.HashData(
                        Thps4J2MeSpriteFile.ReadCompanion(source, stem + extension)));
                }

                var manifest = new Thps4J2MeSpriteManifest(source.DisplayName, sourceHashes, file.CellWidth,
                    file.CellHeight,
                    file.RawStarts, file.Sprites, animations,
                    "One image per authored sequence step; caller-controlled forward/reverse/loop behavior and native timing are not assigned here.",
                    "BOX x/y are draw offsets relative to the object anchor. The fixed viewport translation (30,39), background restoration and gameplay are excluded.")
                {
                    BoxBytes = file.BoxBytes
                };
                WriteText(Path.Combine(directory, "sprites.json"),
                    JsonSerializer.Serialize(manifest, Thps4J2MeSpriteJsonContext.Default.Thps4J2MeSpriteManifest));
                reports.Add(
                    new Thps4J2MeSpriteReport(stem, "exported", file.Sprites.Count, file.Animations.Count, null));
            }

            WriteText(Path.Combine(output, "export.json"),
                JsonSerializer.Serialize(reports, Thps4J2MeSpriteJsonContext.Default.ListThps4J2MeSpriteReport));
            var failures = reports.Count(report => report.Status != "exported");
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Thps4J2MeSprite.Completed", spriteCount, animationCount, failures));
            return failures == 0 ? 0 : 1;

            void WriteImage(string destination, int width, int height, byte[] pixels)
            {
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    temporary => ImageWriter.WritePng(temporary, width, height, pixels), token);
            }

            void WriteText(string destination, string text)
            {
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    temporary => File.WriteAllText(temporary, text), token);
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Thps4J2MeSprite.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static AssetSource[] FindBoxes(string path, JarArchiveFileSystem? jar)
    {
        if (jar is not null)
        {
            var archive = ArchiveAssetBackend.TryBorrowLegacy(jar) ??
                throw new InvalidDataException("The JAR archive could not be opened.");
            return archive.Entries.Where(entry => entry.Directory.Length == 0 &&
                    entry.Name.EndsWith(".box", StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(entry => new ArchiveAssetSource(archive, entry)).ToArray();
        }
        if (!Directory.Exists(path))
        {
            return [new FileSystemAssetSource(path)];
        }
        return Directory.EnumerateFiles(path)
            .Where(file => file.EndsWith(".box", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).Select(file => new FileSystemAssetSource(file)).ToArray();
    }
}

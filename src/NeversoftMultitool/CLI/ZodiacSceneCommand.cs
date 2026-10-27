using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports Zodiac's authored two-dimensional scene planes and metadata.</summary>
public static class ZodiacSceneCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.ZodiacSceneCommand.Create.input.Help") };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.ZodiacSceneCommand.Create.output.Help") };
        var planes = new Option<bool>("--planes")
        { Description = CliHelp.Get("CLI.Help.ZodiacSceneCommand.Create.planes.Help") };
        var command = new Command("zodiac-scene", CliHelp.Get("CLI.Help.ZodiacSceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(planes);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!,
            result.GetValue(output), result.GetValue(planes), token));
        });
        return command;
    }

    internal static int Execute(string input, string? outputDirectory, bool separatePlanes = false,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var source = File.ReadAllBytes(input);
            var entries = ZodiacArchive.IsArchive(source.AsSpan())
                ? ZodiacArchive.GetFileList(source).Where(entry =>
                    entry.Name.EndsWith(".lvc", StringComparison.OrdinalIgnoreCase)
                    && entry.Name.ToLowerInvariant() is not ("modldata.lvc" or "textures.lvc" or "sndefx.lvc"
                        or "peddata.lvc")).ToArray()
                : [new ArchiveEntry { Name = Path.GetFileName(input), Offset = 0, Size = source.Length }];
            if (entries.Length == 0)
            {
                throw new InvalidDataException("The Zodiac archive has no scene members");
            }

            var scenes = new List<(ArchiveEntry Entry, ZodiacScene.Scene Scene)>();
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                var data = source.AsSpan((int)entry.Offset, (int)entry.Size);
                var bank = data.Length > 0 && data[0] == 0x70 ? ZodiacLvc.Decompress(data, token) : data.ToArray();
                scenes.Add((entry, ZodiacScene.Parse(bank, token)));
            }

            var root = Path.GetFullPath(outputDirectory ??
                                        Path.Combine("TestOutput",
                                            Path.GetFileNameWithoutExtension(input) + "-zodiac-scenes"));
            var outputs = new List<(string Path, ZodiacScene.Scene Scene, int? Plane)>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entry, scene) in scenes)
            {
                var stem = Path.ChangeExtension(entry.FullName, null);
                AddOutput(stem + ".png", scene, null);
                if (separatePlanes)
                {
                    foreach (var planeIndex in scene.Planes.Select(plane => plane.Index))
                    {
                        AddOutput(stem + $"-plane-{planeIndex:D2}.png", scene, planeIndex);
                    }
                }
            }

            var manifestPath = Path.Combine(root, "zodiac-scene-manifest.json");
            SourceSafeOutputFile.RejectSourceAliases(manifestPath, input);
            if (!unique.Add(manifestPath))
            {
                throw new InvalidDataException("Zodiac scene output collides with its manifest");
            }

            var manifest = BuildManifest(input, source, scenes, separatePlanes);
            foreach (var output in outputs)
            {
                token.ThrowIfCancellationRequested();
                var image = ZodiacScene.Render(output.Scene, output.Plane, token);
                var png = ImageWriter.WritePngToMemory(image.Width, image.Height, image.Rgba);
                SourceSafeOutputFile.WriteTransactionally(output.Path, [input],
                    temporary => File.WriteAllBytes(temporary, png), token);
            }

            SourceSafeOutputFile.WriteTransactionally(manifestPath, [input],
                temporary => File.WriteAllBytes(temporary, manifest), token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacScene.Completed", scenes.Count, Markup.Escape(root)));
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacScene.Guidance"));
            return 0;

            void AddOutput(string relative, ZodiacScene.Scene scene, int? plane)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac scene");
                if (!unique.Add(path))
                {
                    throw new InvalidDataException("Zodiac scenes resolve to duplicate output paths");
                }

                SourceSafeOutputFile.RejectSourceAliases(path, input);
                outputs.Add((path, scene, plane));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static byte[] BuildManifest(string input, byte[] source,
        IReadOnlyList<(ArchiveEntry Entry, ZodiacScene.Scene Scene)> scenes, bool planes)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 1);
            writer.WriteString("source", Path.GetFileName(input));
            writer.WriteString("sourceSha256", Hash(source));
            writer.WriteString("representation", "Authored two-dimensional tile surface in image coordinates");
            writer.WriteString("limitations",
                "Runtime model placement, collision/occlusion, world projection and sky bindings are not supplied by this reader");
            writer.WriteStartArray("scenes");
            foreach (var (entry, scene) in scenes)
            {
                writer.WriteStartObject();
                writer.WriteString("name", entry.FullName);
                writer.WriteNumber("sourceOffset", entry.Offset);
                writer.WriteNumber("sourceBytes", entry.Size);
                writer.WriteNumber("decodedBytes", scene.Data.Length);
                writer.WriteString("decodedSha256", Hash(scene.Data));
                writer.WriteString("outputName", Path.ChangeExtension(entry.FullName, ".png"));
                writer.WriteNumber("width", scene.Width);
                writer.WriteNumber("height", scene.Height);
                writer.WriteNumber("tileSize", scene.TileSize);
                writer.WriteNumber("tilesWide", scene.TilesWide);
                writer.WriteNumber("tilesHigh", scene.TilesHigh);
                writer.WriteNumber("tileCount", scene.TileCount);
                writer.WriteNumber("fourBppTileCount", scene.FourBppTileCount);
                writer.WriteNumber("paletteIdsOffset", scene.PaletteIdsOffset);
                writer.WriteNumber("paletteRemapsOffset", scene.PaletteRemapsOffset);
                writer.WriteNumber("paletteRemapCount", scene.PaletteRemapCount);
                writer.WriteNumber("paletteOffset", scene.PaletteOffset);
                writer.WriteNumber("metatileOffset", scene.MetatileOffset);
                writer.WriteNumber("metatileCount", scene.MetatileCount);
                writer.WriteString("metatileReferenceLayout",
                    "u32 LE: bits 0..29 tile index, bit30 horizontal flip, bit31 vertical flip");
                writer.WriteStartArray("planes");
                foreach (var plane in scene.Planes)
                {
                    var map = new byte[plane.Metatiles.Length * 2];
                    for (var i = 0; i < plane.Metatiles.Length; i++)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(i * 2, 2), plane.Metatiles[i]);
                    }

                    writer.WriteStartObject();
                    writer.WriteNumber("index", plane.Index);
                    writer.WriteNumber("offset", plane.Offset);
                    writer.WriteNumber("storedBytes", plane.StoredSize);
                    writer.WriteNumber("width", plane.Width);
                    writer.WriteNumber("height", plane.Height);
                    writer.WriteString("decodedMapSha256", Hash(map));
                    writer.WriteBoolean("pngExported", planes);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}

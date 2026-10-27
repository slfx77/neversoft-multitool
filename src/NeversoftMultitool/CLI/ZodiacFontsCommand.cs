using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Physical Zodiac font glyphs and icons with exact source mapping metadata.</summary>
public static class ZodiacFontsCommand
{
    public const string ExportAtlasPolicy =
        "Physical 16x16 source glyphs in 16-column atlases, one per explicit text palette 0..4; icons in a six-column atlas. Unused cells are transparent. Packing is an export convention; raw byte character maps, native logical advances and source selectors are retained separately.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ZodiacFontsCommand.Create.input.Help") };
        var archive = new Argument<string>("archive") { Description = CliHelp.Get("CLI.Help.ZodiacFontsCommand.Create.archive.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.ZodiacFontsCommand.Create.output.Help") };
        var command = new Command("zodiac-fonts",
            CliHelp.Get("CLI.Help.ZodiacFontsCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Arguments.Add(archive);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(archive)!,
            result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, string archive, string? outputDirectory,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var prcStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archiveStream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            var prcBytes = ZodiacNativeCommand.ReadSnapshot(prcStream, 16 * 1024 * 1024, token);
            var archiveBytes = ZodiacNativeCommand.ReadSnapshot(archiveStream, 128 * 1024 * 1024, token);
            var entries = ZodiacArchive.GetFileList(archiveBytes)
                .Where(entry => entry.FullName.EndsWith(".fnt", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 6)
            {
                throw new InvalidDataException("Expected exactly six Zodiac font/icon members");
            }

            var members = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var memberSources = new List<Member>();
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Size > 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac font member exceeds 1 MiB");
                }

                var name = Path.GetFileName(entry.FullName);
                var bytes = archiveBytes.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)).ToArray();
                if (!members.TryAdd(name, bytes))
                {
                    throw new InvalidDataException("Ambiguous Zodiac font member basename");
                }

                memberSources.Add(new Member(name, entry.Offset, entry.Size, Hash(bytes)));
            }

            var bank = ZodiacFontBank.Load(prcBytes, members, token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "zodiac-fonts"));
            var sources = SourceSafeOutputFile.PrepareSources(CollectSources([input, archive], token), token);
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var planned = new List<(string Path, Func<byte[]> Content)>();
            var atlases = new List<Atlas>();
            foreach (var member in members.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                Add("source/" + member.Key, () => member.Value);
            }

            for (var index = 0; index < bank.Fonts.Count; index++)
            {
                var fontIndex = index;
                var font = bank.Fonts[index];
                var name = Path.GetFileNameWithoutExtension(font.Name);
                Add(name + "/metadata.bin", () => font.MetadataStream.Decoded.Data);
                Add(name + "/pixels.bin", () => font.PixelStream.Decoded.Data);
                for (var palette = 0; palette < 5; palette++)
                {
                    var paletteIndex = palette;
                    var outputName = $"{name}/palette_{paletteIndex}.png";
                    Add(outputName,
                        () => Encode(font.Name, paletteIndex, outputName,
                            bank.RenderFontAtlas(fontIndex, paletteIndex, token)));
                }
            }

            Add("icons.png", () => Encode("icons.fnt", null, "icons.png", bank.RenderIconAtlas(token)));
            Add("zodiac-fonts-manifest.json", () =>
            {
                var manifest = new Manifest(1, new Carrier(Path.GetFileName(input), Hash(prcBytes), prcBytes.Length),
                    new Carrier(Path.GetFileName(archive), Hash(archiveBytes), archiveBytes.Length), memberSources,
                    ExportAtlasPolicy, ZodiacFontBank.RasterPolicy, bank, atlases);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ZodiacFontsJsonContext.Default.Manifest);
                if (bytes.Length > 8 * 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac font manifest exceeds 8 MiB");
                }

                return bytes;
            });
            // All destinations have been validated before any atlas rendering. The publication
            // helper materializes every PNG/JSON and rechecks every alias before its first write.
            ZodiacActorSceneCommand.PublishOutputs(planned, sources, token, 32L * 1024 * 1024);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacFonts.Completed", bank.Fonts.Count, bank.Icons.Count, atlases.Count, Markup.Escape(root)));
            return 0;

            byte[] Encode(string name, int? palette, string relative, ZodiacFontBank.Raster raster)
            {
                token.ThrowIfCancellationRequested();
                if (raster.Width is <= 0 or > 256 || raster.Height is <= 0 or > 256 ||
                    raster.Rgba.Length != raster.Width * raster.Height * 4)
                {
                    throw new InvalidDataException("Zodiac font atlas exceeds its physical glyph bound");
                }

                var png = ImageWriter.WritePngToMemory(raster.Width, raster.Height, raster.Rgba);
                atlases.Add(new Atlas(name, palette, relative, raster.Width, raster.Height, raster.Rectangles,
                    Hash(raster.Rgba), Hash(png)));
                return png;
            }

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac fonts");
                if (!unique.Add(path))
                {
                    throw new InvalidDataException("Duplicate Zodiac font output path");
                }

                sources.RejectAliases(path);
                planned.Add((path, content));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static string[] CollectSources(IEnumerable<string> inputs, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var directory in inputs.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!files.Add(file))
                {
                    continue;
                }

                bytes += new FileInfo(file).Length;
                if (files.Count > 16384 || bytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac adjacent original inventory exceeds 16,384 files or 512 MiB");
                }
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Carrier(string Name, string Sha256, int Bytes);

    internal sealed record Member(string Name, long Offset, long StoredBytes, string Sha256);

    internal sealed record Atlas(
        string SourceName,
        int? PaletteIndex,
        string OutputName,
        int Width,
        int Height,
        IReadOnlyList<ZodiacFontBank.Rectangle> Rectangles,
        string RgbaSha256,
        string PngSha256);

    internal sealed record Manifest(
        int SchemaVersion,
        Carrier Prc,
        Carrier Archive,
        IReadOnlyList<Member> Members,
        string AtlasPolicy,
        string RasterPolicy,
        ZodiacFontBank Assets,
        IReadOnlyList<Atlas> Atlases);
}

using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class GbcTextCommand
{
    internal const int ExportByteLimit = 32 * 1024 * 1024;

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcTextCommand.Create.input.Help") };
        var first = new Option<string?>("--first")
        { Description = CliHelp.Get("CLI.Help.GbcTextCommand.Create.first.Help") };
        var second = new Option<string?>("--second") { Description = CliHelp.Get("CLI.Help.GbcTextCommand.Create.second.Help") };
        var style = new Option<int>("--style")
        { Description = CliHelp.Get("CLI.Help.GbcTextCommand.Create.style.Help") };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.GbcTextCommand.Create.output.Help") };
        var command = new Command("gbc-text",
            CliHelp.Get("CLI.Help.GbcTextCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(first);
        command.Options.Add(second);
        command.Options.Add(style);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output),
            result.GetValue(first), result.GetValue(second), result.GetValue(style), token));
        });
        return command;
    }

    internal static int Execute(string input, string? outputDirectory, string? first = null, string? second = null,
        int style = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if ((uint)style >= 4)
            {
                throw new ArgumentOutOfRangeException(nameof(style));
            }

            using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != GbcThps3SpriteCatalog.SupportedRomBytes)
            {
                throw new InvalidDataException("Unsupported THPS3 font cartridge size");
            }

            var rom = new byte[(int)stream.Length];
            stream.ReadExactly(rom);
            var catalog = GbcThps3TextCatalog.Load(rom, token);
            var composed = first is null && second is null
                ? null
                : catalog.ComposeText(first ?? "", second ?? "", style, token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-text"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var planned = new List<(string Relative, string Path, string Kind, Func<byte[]> Content)>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rasters = new List<Raster>();
            var artifacts = new List<Artifact>();
            var sourceArtifacts = new List<SourceArtifact>();
            foreach (var source in catalog.Sources)
            {
                var relative = $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin";
                sourceArtifacts.Add(new SourceArtifact(source, relative));
                Add(relative, "sourceRomRegion", () => catalog.ReadSource(source));
            }

            for (var index = 0; index < 4; index++)
            {
                var paletteStyle = index;
                Add($"palettes/style_{paletteStyle}.native.bin", "constructedNativePalette",
                    () => catalog.ReadNativePalette(paletteStyle));
                for (var sheet = 0; sheet < 2; sheet++)
                {
                    var fontSheet = sheet;
                    var path = $"fonts/sheet_{fontSheet}_style_{paletteStyle}.png";
                    Add(path, "fontAtlas",
                        () => Png(path, catalog.RenderAtlas(fontSheet, paletteStyle, token), paletteStyle, fontSheet));
                }
            }

            TextMetadata? text = null;
            if (composed is not null)
            {
                Add("text.png", "composedText",
                    () => Png("text.png", catalog.RenderComposition(composed, token: token), style, null));
                Add("text.2bpp.bin", "composedTextArt", composed.ReadArt);
                Add("text-frame.bin", "activeRuntimeTemplate", composed.ReadActiveTemplate);
                Add("text-template.bin", "fullRuntimeTemplate", composed.ReadFullTemplate);
                text = new TextMetadata(composed.OriginalLines, composed.EffectiveLines, composed.LineWidths,
                    composed.MeasuredWidth,
                    composed.PieceCount, style, composed.ShorteningEvents, composed.GetLayout(), "text.png",
                    "text.2bpp.bin",
                    "text-frame.bin", "text-template.bin", $"palettes/style_{style}.native.bin");
            }

            Add("gbc-text-manifest.json", "manifest", () => JsonSerializer.SerializeToUtf8Bytes(
                new Manifest(1, "thps3-gbc", Path.GetFileName(input), catalog.RomSha256,
                    GbcThps3TextCatalog.InputPolicy,
                    GbcThps3TextCatalog.RuntimePolicy, ExportByteLimit, catalog.FontSheets, catalog.Styles,
                    catalog.SourceEvidence,
                    sourceArtifacts, rasters, text, artifacts), GbcTextJsonContext.Default.Manifest));
            var prepared = new List<(string Path, byte[] Bytes)>();
            long bytes = 0;
            foreach (var item in planned)
            {
                token.ThrowIfCancellationRequested();
                var raw = item.Content();
                bytes += raw.Length;
                if (bytes > ExportByteLimit)
                {
                    throw new InvalidDataException("THPS3 font export exceeds32MiB");
                }

                if (item.Kind != "manifest")
                {
                    artifacts.Add(new Artifact(item.Relative, item.Kind, raw.Length, Hash(raw)));
                }

                prepared.Add((item.Path, raw));
            }

            foreach (var item in prepared)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in prepared)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcText.Completed", rasters.Count, Markup.Escape(root)));
            return 0;

            void Add(string relative, string kind, Func<byte[]> content)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "THPS3 text");
                if (!destinations.Add(path) || Directory.Exists(path))
                {
                    throw new InvalidDataException("Conflicting THPS3 text output");
                }

                for (var parent = Path.GetDirectoryName(path);
                     parent is not null;
                     parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("THPS3 text output parent is a file");
                    }
                }

                sources.RejectAliases(path);
                planned.Add((relative, path, kind, content));
            }

            byte[] Png(string path, Image<Rgba32> image, int paletteStyle, int? fontSheet)
            {
                using (image)
                {
                    var pixels = new byte[image.Width * image.Height * 4];
                    image.CopyPixelDataTo(pixels);
                    var png = ImageWriter.WritePngToMemory(image.Width, image.Height, pixels);
                    rasters.Add(new Raster(path, image.Width, image.Height, Hash(pixels), paletteStyle, fontSheet));
                    return png;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var path = Path.GetFullPath(input);
        yield return path;
        foreach (var sibling in Directory.EnumerateFiles(Path.GetDirectoryName(path)!))
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(sibling, path, StringComparison.OrdinalIgnoreCase))
            {
                yield return sibling;
            }
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);

    internal sealed record SourceArtifact(GbcThps3TextCatalog.Source Source, string Path);

    internal sealed record Raster(string Path, int Width, int Height, string RgbaSha256, int Style, int? FontSheet);

    internal sealed record TextMetadata(
        IReadOnlyList<string> OriginalLines,
        IReadOnlyList<string> EffectiveLines,
        IReadOnlyList<int> LineWidths,
        int MeasuredWidth,
        int PieceCount,
        int StyleIndex,
        IReadOnlyList<GbcThps3TextCatalog.Shortening> ShorteningEvents,
        GbcThps3TextCatalog.Layout Layout,
        string Image,
        string Art,
        string ActiveTemplate,
        string FullTemplate,
        string Palette);

    internal sealed record Manifest(
        int SchemaVersion,
        string TitleId,
        string SourceName,
        string SourceSha256,
        string InputPolicy,
        string RuntimePolicy,
        int MaximumOutputBytes,
        IReadOnlyList<GbcThps3TextCatalog.FontSheet> Fonts,
        IReadOnlyList<GbcThps3TextCatalog.PaletteStyle> Styles,
        IReadOnlyList<GbcThps3TextCatalog.Evidence> Evidence,
        IReadOnlyList<SourceArtifact> Sources,
        IReadOnlyList<Raster> Rasters,
        TextMetadata? Text,
        IReadOnlyList<Artifact> Artifacts);
}

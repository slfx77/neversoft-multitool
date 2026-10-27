using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using SixLabors.ImageSharp;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports source-bound THPS1/2 generic sprites with their owned artwork and palette contexts.</summary>
public static partial class GbcGenericSpritesCommand
{
    internal const int ExportByteLimit = 8 * 1024 * 1024;

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcGenericSpritesCommand.Create.input.Help") };
        var context = new Option<int?>("--context") { Description = CliHelp.Get("CLI.Help.GbcGenericSpritesCommand.Create.context.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcGenericSpritesCommand.Create.output.Help") };
        var command = new Command("gbc-generic-sprites", CliHelp.Get("CLI.Help.GbcGenericSpritesCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(context);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(context),
            result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, int? context = null, string? outputDirectory = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (context is < 0) throw new ArgumentOutOfRangeException(nameof(context));
            input = Path.GetFullPath(input);
            using var handle = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (handle.Length is not (1048576 or 2097152)) throw new InvalidDataException("Unsupported generic sprite cartridge extent");
            var rom = new byte[(int)handle.Length];
            handle.ReadExactly(rom);
            var plan = CreatePlan(rom, token);
            if (context >= plan.Previews.Count) throw new ArgumentOutOfRangeException(nameof(context));
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-generic-sprites"));
            var protection = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var files = new List<(string Path, byte[] Bytes)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources = new List<SourceFile>();
            var contexts = new List<Context>();
            var artifacts = new List<Artifact>();
            var totalBytes = 0;
            foreach (var original in plan.Sources)
            {
                var source = original.Metadata;
                var bytes = original.Bytes;
                if (Hash(bytes) != source.Sha256 || !rom.AsSpan(source.RomOffset, source.Bytes).SequenceEqual(bytes))
                    throw new InvalidDataException("Generic sprite source differs from its catalog");
                var path = $"sources/rom-{source.Bank:x2}-{source.Address:x4}-{source.Bytes}.bin";
                Add(path, "originalCartridgeRange", bytes);
                sources.Add(new SourceFile(source, path));
            }

            foreach (var preview in plan.Previews)
            {
                token.ThrowIfCancellationRequested();
                if (context.HasValue && preview.Index != context.Value) continue;
                var prefix = $"context_{preview.Index:D3}";
                var palette = preview.ReadPalette();
                var tiles = preview.ReadTiles();
                var oam = preview.ReadOam();
                Add(prefix + "/palette-rgb555.bin", preview.PaletteKind, palette);
                Add(prefix + "/tile-upload.bin", preview.TileKind, tiles);
                Add(prefix + "/normalized-oam.bin", "isolatedPreviewOam", oam);
                using var image = preview.Render(token);
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                var png = ImageWriter.WritePngToMemory(image.Width, image.Height, pixels);
                Add(prefix + "/sprite.png", preview.IsEmpty ? "emptyGeometryPreview" : "normalizedSpritePreview", png);
                contexts.Add(new Context(preview.Index, preview.FrameIndex, preview.NativeGroup, preview.NativeKind,
                    preview.Family, preview.Character, preview.Clothing, preview.IsEmpty,
                    preview.SourceBounds, preview.IsEmpty ? null : 8 - preview.SourceBounds.Left,
                    preview.IsEmpty ? null : 16 - preview.SourceBounds.Top, preview.VramBank, preview.VramAddress,
                    prefix, image.Width, image.Height, Hash(palette), Hash(tiles), Hash(oam), Hash(pixels), Hash(png)));
            }
            if (contexts.Count != (context.HasValue ? 1 : plan.Previews.Count))
                throw new InvalidDataException("Generic sprite context catalog changed");
            var manifest = new Manifest(1, plan.TitleId, Path.GetFileName(input), Hash(rom), context,
                plan.Scope, plan.ContextPolicy, plan.PreviewPolicy, plan.PalettePolicy, plan.VisibilityPolicy,
                plan.Previews.Count, ExportByteLimit, plan.Catalog, sources.AsReadOnly(), contexts.AsReadOnly(), artifacts.AsReadOnly());
            Add("gbc-generic-sprites-manifest.json", "manifest", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcGenericSpritesJsonContext.Default.Manifest, ExportByteLimit - totalBytes), false);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                protection.RejectAliases(file.Path);
            }
            foreach (var file in files)
                SourceSafeOutputFile.WriteTransactionally(file.Path, protection,
                    temporary => File.WriteAllBytes(temporary, file.Bytes), token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcGenericSprites.Completed", contexts.Count, Markup.Escape(root)));
            return 0;

            void Add(string relative, string kind, byte[] bytes, bool describe = true)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "GBC generic sprites");
                if (!names.Add(relative) || Directory.Exists(path))
                    throw new InvalidDataException("Duplicate or directory generic-sprite destination");
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                    if (File.Exists(parent)) throw new InvalidDataException("Generic-sprite destination ancestor is a file");
                protection.RejectAliases(path);
                if (files.Count >= 2048 || bytes.Length > ExportByteLimit - totalBytes)
                    throw new InvalidDataException("Generic sprite export exceeds its file or byte bound");
                files.Add((path, bytes));
                totalBytes += bytes.Length;
                if (describe) artifacts.Add(new Artifact(relative, kind, bytes.Length, Hash(bytes)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(input)!))
        {
            token.ThrowIfCancellationRequested();
            bytes += new FileInfo(path).Length;
            if (++count > 4096 || bytes > 128 * 1024 * 1024)
                throw new InvalidDataException("Generic sprite adjacent source inventory exceeds its bound");
            yield return path;
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal sealed record SourceMetadata(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    internal sealed record SourceFile(SourceMetadata Source, string Path);
    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);
    internal sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    internal sealed record Context(int Index, int FrameIndex, int? NativeGroup, int? NativeKind, string Family,
        int? Character, int? Clothing, bool IsEmpty, Bounds SourceBounds, int? PreviewOamX, int? PreviewOamY, int VramBank, int VramAddress,
        string Directory, int Width, int Height, string PaletteSha256, string TileUploadSha256,
        string NormalizedOamSha256, string RgbaSha256, string PngSha256);
    internal sealed record Manifest(int SchemaVersion, string TitleId, string InputName, string RomSha256,
        int? SelectedContext, string Scope, string ContextPolicy, string PreviewPolicy, string PalettePolicy,
        string VisibilityPolicy, int SourceContextCount, int ExportByteLimit, JsonElement Catalog,
        IReadOnlyList<SourceFile> Sources, IReadOnlyList<Context> Contexts, IReadOnlyList<Artifact> Artifacts);
}

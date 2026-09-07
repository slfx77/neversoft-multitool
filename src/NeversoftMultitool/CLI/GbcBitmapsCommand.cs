using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports source-proven GBC bitmap descriptors and their native streams.</summary>
public static class GbcBitmapsCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Supported THPS1, THPS2 or THPS3 GBC cartridge" };
        var output = new Option<string?>("-o", "--output") { Description = "Output directory" };
        var command = new Command("gbc-bitmaps", "Export source-proven GBC bitmap backgrounds as PNG with native graphics and metadata");
        command.Arguments.Add(input); command.Options.Add(output);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output), token)));
        return command;
    }

    internal sealed record Raster(int Index, string Path, int Width, int Height, string RgbaSha256, string PngSha256, int SourceIndex, string SourceKind);
    internal sealed record MetatilePrefix(int MapIndex, int RomOffset, int Bytes, string Sha256);
    internal sealed record HighColor(string RasterPolicy, GbcThps2HighColorCatalog.SourceRegion RowOffsetTable,
        GbcThps2HighColorCatalog.SourceRegion TileMapSource, GbcThps2HighColorCatalog.SourceRegion AttributeSource,
        GbcThps2HighColorCatalog.SourceRegion PaletteStreamSource, IReadOnlyList<GbcThps2HighColorCatalog.Transfer> Transfers,
        IReadOnlyList<GbcThps2HighColorCatalog.PaletteChunk> PaletteChunks, IReadOnlyList<GbcThps2HighColorCatalog.Scanline> Scanlines,
        IReadOnlyList<GbcThps2HighColorCatalog.SourceEvidence> Evidence, GbcThps2HighColorCatalog.PromptSource Prompt);
    internal sealed record Thps3HighColorMetadata(string RasterPolicy,
        IReadOnlyList<GbcThps3HighColorCatalog.Picture> Pictures, GbcThps3HighColorCatalog.PromptSource Prompt,
        IReadOnlyList<GbcThps3HighColorCatalog.SourceEvidence> Evidence);
    internal sealed record Manifest(int SchemaVersion, string SourceName, string SourceSha256,
        GbcCartridgeHeader Header, string RasterPolicy, IReadOnlyList<GbcThps3BitmapCatalog.Bitmap> Bitmaps,
        IReadOnlyList<Raster> Rasters, string TitleId, IReadOnlyList<GbcBitmapCatalog.Entry> Entries,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GbcThps1ScreenCatalog.Map>? Thps1Maps,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GbcThps1ScreenCatalog.Screen>? Thps1Screens,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MetatilePrefix>? Thps1MetatilePrefixes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GbcThps2ScreenCatalog.Map>? Thps2Maps,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GbcThps2ScreenCatalog.Screen>? Thps2Screens,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GbcThps2ScreenCatalog.CompressedResource>? Thps2CompressedResources,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HighColor? Thps2HighColor,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Thps3HighColor);

    internal static int Execute(string input, string? outputDirectory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length is < 32768 or > GbcCartridgeHeader.MaximumRomBytes)
                throw new InvalidDataException("GBC cartridge exceeds its 8 MiB bound");
            var rom = new byte[(int)source.Length]; source.ReadExactly(rom);
            var header = GbcCartridgeHeader.Read(rom);
            var catalog = GbcBitmapCatalog.Load(rom, token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-bitmaps"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var planned = new List<(string Path, Func<byte[]> Content)>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rasters = new List<Raster>();
            var metatilePrefixes = new List<MetatilePrefix>();
            HighColor? highColorMetadata = null;
            JsonElement? thps3HighColorMetadata = null;
            if (catalog.Thps1 is { } thps1)
            {
                // Every authored map remains available, including null records and
                // maps whose image owners have not been proven. Their metadata
                // explicitly distinguishes those cases from rendered backgrounds.
                foreach (var map in thps1.Maps)
                {
                    var sourceIndex = map.Index; var stem = $"maps/map_{sourceIndex:D2}";
                    Add(stem + "/descriptor.bin", () => thps1.ReadMapDescriptor(sourceIndex));
                    if (map.MapRomOffset is { } sourceOffset)
                    {
                        Add(stem + "/map.stored.bin", () => rom.AsSpan(sourceOffset, map.MapBytes).ToArray());
                        Add(stem + "/tiles.bin", () => thps1.ReadTileIndices(sourceIndex));
                        Add(stem + "/attributes.bin", () => thps1.ReadAttributes(sourceIndex));
                        var blocks = map.MapBytes / 2; var maximumBlock = 0;
                        for (var block = 0; block < blocks; block++)
                            maximumBlock = Math.Max(maximumBlock, rom[sourceOffset + block] | rom[sourceOffset + blocks + block] << 8);
                        var prefixOffset = map.MetatileBank * 16384 + map.MetatileAddress - 0x4000;
                        var prefixBytes = checked((maximumBlock + 1) * 8);
                        if (map.MetatileAddress < 0x4000 || prefixBytes > 0x8000 - map.MetatileAddress)
                            throw new InvalidDataException("THPS1 metatile prefix exceeds its selected source bank");
                        var prefix = rom.AsSpan(prefixOffset, prefixBytes).ToArray();
                        metatilePrefixes.Add(new(sourceIndex, prefixOffset, prefixBytes, Hash(prefix)));
                        // Exact dictionary prefix through the highest referenced record;
                        // it may contain unused intervening records, not a claimed table extent.
                        Add(stem + "/metatile-prefix.bin", () => prefix);
                    }
                }
                foreach (var screen in thps1.Screens)
                {
                    var sourceIndex = screen.MapIndex; var stem = screen.Name;
                    Add(stem + "/palette.bin", () => thps1.ReadPalette(sourceIndex));
                    foreach (var transfer in screen.Transfers.DistinctBy(transfer => transfer.Index))
                    {
                        var transferIndex = transfer.Index;
                        Add($"{stem}/transfer_{transferIndex:D3}.bin", () => thps1.ReadTransferSource(sourceIndex, transferIndex));
                    }
                }
            }
            if (catalog.Thps2 is { } thps2)
            {
                foreach (var map in thps2.Maps)
                {
                    var sourceIndex = map.Index; var stem = $"maps/map_{sourceIndex:D2}";
                    Add(stem + "/descriptor.bin", () => thps2.ReadMapDescriptor(sourceIndex));
                    if (map.MapRomOffset != null)
                    {
                        Add(stem + "/map.stored.bin", () => thps2.ReadMapSource(sourceIndex));
                        Add(stem + "/tiles.bin", () => thps2.ReadTileIndices(sourceIndex));
                        Add(stem + "/attributes.bin", () => thps2.ReadAttributes(sourceIndex));
                        Add(stem + "/metatile-prefix.bin", () => thps2.ReadMetatileSource(sourceIndex));
                    }
                }
                foreach (var screen in thps2.Screens)
                {
                    var sourceIndex = screen.MapIndex; var stem = screen.Name;
                    Add(stem + "/palette.bin", () => thps2.ReadPalette(sourceIndex));
                    Add(stem + "/effective-attributes.bin", () => thps2.ReadEffectiveAttributes(sourceIndex));
                    foreach (var upload in screen.Uploads)
                    {
                        var order = upload.Order;
                        Add($"{stem}/upload_{order:D2}_transfer_{upload.Transfer.Index:D3}.bin",
                            () => thps2.ReadUploadSource(sourceIndex, order));
                    }
                }
                foreach (var resource in thps2.CompressedResources)
                {
                    var selector = resource.Index; var stem = $"compressed/resource_{selector:D2}";
                    Add(stem + ".stored.bin", () => thps2.ReadCompressedSource(selector));
                    Add(stem + ".decoded.bin", () => thps2.ReadCompressedDecoded(selector));
                }
            }
            if (catalog.Thps2HighColor is { } highColor)
            {
                const string stem = "highcolor_title";
                Add(stem + "/tiles.bin", highColor.ReadTileIndices);
                Add(stem + "/attributes.bin", highColor.ReadAttributes);
                Add(stem + "/row-offsets.bin", highColor.ReadRowOffsets);
                Add(stem + "/palette-stream.bin", highColor.ReadPaletteStream);
                foreach (var transfer in highColor.Transfers)
                {
                    var transferIndex = transfer.Index;
                    Add($"{stem}/transfer_{transferIndex:D3}.bin", () => highColor.ReadTransferSource(transferIndex));
                }
                Add(stem + "/prompt/object-table.bin", highColor.ReadPromptObjectTable);
                Add(stem + "/prompt/palette.bin", highColor.ReadPromptPalette);
                Add(stem + "/prompt/transfer.bin", highColor.ReadPromptTransferSource);
                highColorMetadata = new(GbcThps2HighColorCatalog.RasterPolicy, highColor.RowOffsetTable,
                    highColor.TileMapSource, highColor.AttributeSource, highColor.PaletteStreamSource,
                    highColor.Transfers, highColor.PaletteChunks, highColor.Scanlines, highColor.Evidence, highColor.Prompt);
            }
            if (catalog.Thps3 is { } thps3)
                foreach (var bitmap in thps3.Bitmaps)
                {
                    var sourceIndex = bitmap.Index; var stem = $"bitmap_{sourceIndex:D2}";
                    Add(stem + "/descriptor.bin", () => thps3.ReadDescriptor(sourceIndex));
                    Add(stem + "/palette.bin", () => thps3.ReadPalette(sourceIndex));
                    foreach (var stream in bitmap.Streams)
                    {
                        var slot = stream.Slot;
                        Add($"{stem}/stream_{slot}.stored.bin", () => thps3.ReadStoredStream(sourceIndex, slot));
                        Add($"{stem}/stream_{slot}.decoded.bin", () => thps3.ReadDecodedStream(sourceIndex, slot));
                    }
                }
            if (catalog.Thps3HighColor is { } thps3HighColor)
            {
                foreach (var picture in thps3HighColor.Pictures)
                {
                    var sourceIndex = picture.Index; var stem = picture.Name;
                    Add(stem + "/descriptor.bin", () => thps3HighColor.ReadDescriptor(sourceIndex));
                    for (var slot = 0; slot < picture.Streams.Count; slot++)
                    {
                        var sourceSlot = slot;
                        Add($"{stem}/stream_{slot}.stored.bin", () => thps3HighColor.ReadStoredStream(sourceIndex, sourceSlot));
                        Add($"{stem}/stream_{slot}.decoded.bin", () => thps3HighColor.ReadDecodedStream(sourceIndex, sourceSlot));
                    }
                }
                Add("highcolor_00/prompt/tiles.stored.bin", thps3HighColor.ReadPromptStored);
                Add("highcolor_00/prompt/tiles.decoded.bin", thps3HighColor.ReadPromptTiles);
                Add("highcolor_00/prompt/palettes.bin", thps3HighColor.ReadPromptPalettes);
                thps3HighColorMetadata = JsonSerializer.SerializeToElement(new Thps3HighColorMetadata(
                    GbcThps3HighColorCatalog.RasterPolicy, thps3HighColor.Pictures, thps3HighColor.Prompt, thps3HighColor.Evidence),
                    GbcThps3HighColorJsonContext.Default.Thps3HighColorMetadata);
            }
            foreach (var bitmap in catalog.Entries)
            {
                var index = bitmap.Index;
                var stem = catalog.Thps3 != null && bitmap.SourceKind == "bitmap" ? $"bitmap_{bitmap.SourceIndex:D2}" : bitmap.Name;
                Add(stem + ".png", () =>
                {
                    token.ThrowIfCancellationRequested();
                    using var image = catalog.Render(index, token);
                    var rgba = new byte[image.Width * image.Height * 4]; image.CopyPixelDataTo(rgba);
                    using var encoded = new MemoryStream(); image.SaveAsPng(encoded); var png = encoded.ToArray();
                    rasters.Add(new(index, stem + ".png", image.Width, image.Height, Hash(rgba), Hash(png), bitmap.SourceIndex, bitmap.SourceKind));
                    return png;
                });
            }
            Add("gbc-bitmaps-manifest.json", () => JsonSerializer.SerializeToUtf8Bytes(
                new Manifest(1, Path.GetFileName(input), Hash(rom), header, catalog.RasterPolicy,
                    catalog.Thps3?.Bitmaps ?? [], rasters, catalog.TitleId, catalog.Entries,
                    catalog.Thps1?.Maps, catalog.Thps1?.Screens, catalog.Thps1 == null ? null : metatilePrefixes,
                    catalog.Thps2?.Maps, catalog.Thps2?.Screens, catalog.Thps2?.CompressedResources, highColorMetadata, thps3HighColorMetadata),
                GbcBitmapsJsonContext.Default.Manifest));
            var materialized = new List<(string Path, byte[] Bytes)>(); long total = 0;
            foreach (var output in planned)
            {
                token.ThrowIfCancellationRequested();
                var bytes = output.Content(); total += bytes.Length;
                if (total > 16 * 1024 * 1024) throw new InvalidDataException("GBC bitmap export exceeds 16 MiB");
                materialized.Add((output.Path, bytes));
            }
            foreach (var output in materialized) { token.ThrowIfCancellationRequested(); sources.RejectAliases(output.Path); }
            foreach (var output in materialized)
                SourceSafeOutputFile.WriteTransactionally(output.Path, sources,
                    temporary => File.WriteAllBytes(temporary, output.Bytes), token);
            AnsiConsole.MarkupLine($"Exported [green]{rasters.Count}[/] GBC bitmap records to [green]{Markup.Escape(root)}[/]");
            return 0;

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "GBC bitmaps");
                if (!destinations.Add(path)) throw new InvalidDataException("Duplicate GBC bitmap output");
                if (Directory.Exists(path)) throw new InvalidDataException("GBC bitmap destination is a directory");
                for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                    if (File.Exists(parent)) throw new InvalidDataException("GBC bitmap destination parent is a file");
                sources.RejectAliases(path); planned.Add((path, content));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}"); return 1;
        }
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0; long total = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(input))!))
        {
            token.ThrowIfCancellationRequested();
            total += new FileInfo(path).Length;
            if (++count > 4096 || total > 128 * 1024 * 1024)
                throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
            yield return path;
        }
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcBitmapsCommand.Manifest))]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Map), TypeInfoPropertyName = "Thps2Map")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Map>), TypeInfoPropertyName = "Thps2Maps")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Screen), TypeInfoPropertyName = "Thps2Screen")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Screen>), TypeInfoPropertyName = "Thps2Screens")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Transfer), TypeInfoPropertyName = "Thps2Transfer")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Transfer>), TypeInfoPropertyName = "Thps2Transfers")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Palette), TypeInfoPropertyName = "Thps2Palette")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.SelectorContext), TypeInfoPropertyName = "Thps2SelectorContext")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.SelectorContext>), TypeInfoPropertyName = "Thps2SelectorContexts")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.SourceEvidence), TypeInfoPropertyName = "Thps2SourceEvidence")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.SourceEvidence>), TypeInfoPropertyName = "Thps2SourceEvidenceList")]
[JsonSerializable(typeof(GbcThps2HighColorCatalog.Transfer), TypeInfoPropertyName = "HighColorTransfer")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2HighColorCatalog.Transfer>), TypeInfoPropertyName = "HighColorTransfers")]
[JsonSerializable(typeof(GbcThps2HighColorCatalog.SourceEvidence), TypeInfoPropertyName = "HighColorSourceEvidence")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2HighColorCatalog.SourceEvidence>), TypeInfoPropertyName = "HighColorSourceEvidenceList")]
internal sealed partial class GbcBitmapsJsonContext : JsonSerializerContext;

// Separate context avoids collisions with THPS2's nested Scanline/SourceEvidence records.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcBitmapsCommand.Thps3HighColorMetadata))]
internal sealed partial class GbcThps3HighColorJsonContext : JsonSerializerContext;

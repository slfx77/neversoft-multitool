using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Source-preserving scrolling level exports for the THPS1/2 cartridge families.</summary>
internal static partial class GbcThps12LevelsExport
{
    internal static int ExecuteThps2(string input, string? outputDirectory, byte[] rom, CancellationToken token)
    {
        var catalog = GbcThps2LevelCatalog.Load(rom, token);
        var batch = new Batch(input, outputDirectory, token);
        foreach (var level in catalog.Levels)
        {
            var index = level.Index;
            var stem = $"level_{index:D2}";
            batch.Add(stem + "/descriptor.bin", "scrollingMapDescriptor", index, null,
                () => catalog.ReadDescriptor(index));
            batch.Add(stem + "/chunk-grid.bin", "rowMajorChunkGrid", index, null, () => catalog.ReadChunkGrid(index));
            batch.Add(stem + "/chunk-far-pointers.bin", "chunkFarPointerPrefix", index, null,
                () => catalog.ReadChunkFarPointers(index));
            batch.Add(stem + "/metatile-dictionary-prefix.bin", "metatileDictionaryRequiredPrefix", index, null,
                () => catalog.ReadMetatilePrefix(index));
            batch.Add(stem + "/tiles.bin", "expandedTileIndices", index, null, () => catalog.ReadTileIndices(index));
            batch.Add(stem + "/attributes.bin", "expandedAttributes", index, null, () => catalog.ReadAttributes(index));
            batch.Add(stem + "/palette-rgb555.bin", "nativeDirectCopyPalette", index, null,
                () => catalog.ReadPalette(index));
            foreach (var chunk in level.Chunks)
            {
                var chunkIndex = chunk.Index;
                batch.Add($"{stem}/chunk_{chunkIndex:D2}.bin", "splitPlaneMetatileChunk", index, chunkIndex,
                    () => catalog.ReadChunk(index, chunkIndex));
            }

            foreach (var upload in level.Uploads)
            {
                var order = upload.Order;
                batch.Add($"{stem}/upload_{order:D2}_transfer_{upload.TransferIndex:D3}.bin", "orderedTileUpload",
                    index, order,
                    () => catalog.ReadTransferSource(index, order));
            }

            batch.AddRaster(index, stem + "/background.png", () => catalog.RenderBackground(index, token));
        }

        foreach (var table in catalog.SelectorTables)
        {
            batch.Add($"tables/{table.Role}.bin", "nativeSelectorTable", null, null,
                () => catalog.ReadSource(table.Source));
        }

        batch.Publish(rom, "thps2-gbc", GbcThps2LevelCatalog.RasterPolicy,
            GbcThps2LevelCatalog.DictionaryExtentPolicy,
            JsonSerializer.SerializeToElement(catalog, GbcThps2LevelsExportJsonContext.Default.GbcThps2LevelCatalog));
        return 0;
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0;
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(input))!))
        {
            token.ThrowIfCancellationRequested();
            total += new FileInfo(path).Length;
            if (++count > 4096 || total > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
            }

            yield return path;
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        GbcCartridgeHeader Header,
        string Scope,
        string RasterPolicy,
        string DictionaryExtentPolicy,
        JsonElement Catalog,
        IReadOnlyList<GbcLevelsCommand.Raster> Rasters,
        IReadOnlyList<GbcLevelsCommand.Artifact> Artifacts);

    private sealed class Batch
    {
        private readonly List<GbcLevelsCommand.Artifact> _artifacts = [];
        private readonly HashSet<string> _destinations = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _input;
        private readonly List<(string Path, Func<byte[]> Content)> _planned = [];
        private readonly List<GbcLevelsCommand.Raster> _rasters = [];
        private readonly string _root;
        private readonly SourceSafeOutputFile.PreparedSources _sources;
        private readonly CancellationToken _token;

        public Batch(string input, string? outputDirectory, CancellationToken token)
        {
            _input = input;
            _root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-levels"));
            _token = token;
            _sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
        }

        public void Add(string relative, string kind, int? index, int? slot, Func<byte[]> content)
        {
            _token.ThrowIfCancellationRequested();
            var path = ArchiveExtractionPath.GetContainedPath(_root, relative, "GBC levels");
            if (!_destinations.Add(path))
            {
                throw new InvalidDataException("Duplicate GBC level output");
            }

            if (Directory.Exists(path))
            {
                throw new InvalidDataException("GBC level destination is a directory");
            }

            for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (File.Exists(parent))
                {
                    throw new InvalidDataException("GBC level destination parent is a file");
                }
            }

            _sources.RejectAliases(path);
            _planned.Add((path, () =>
            {
                var bytes = content();
                if (kind != "manifest")
                {
                    _artifacts.Add(
                        new GbcLevelsCommand.Artifact(relative, kind, index, slot, bytes.Length, Hash(bytes)));
                }

                return bytes;
            }));
        }

        public void AddRaster(int index, string path, Func<Image<Rgba32>> render)
        {
            Add(path, "initialBackground", index, null, () =>
            {
                _token.ThrowIfCancellationRequested();
                using var image = render();
                var rgba = new byte[checked(image.Width * image.Height * 4)];
                image.CopyPixelDataTo(rgba);
                using var encoded = new MemoryStream();
                image.SaveAsPng(encoded);
                var png = encoded.ToArray();
                _rasters.Add(new GbcLevelsCommand.Raster(index, "initialBackground", path, image.Width, image.Height,
                    Hash(rgba), Hash(png)));
                return png;
            });
        }

        public void Publish(byte[] rom, string titleId, string rasterPolicy, string dictionaryPolicy,
            JsonElement catalog)
        {
            Add("gbc-levels-manifest.json", "manifest", null, null, () => JsonSerializer.SerializeToUtf8Bytes(
                new Manifest(1, Path.GetFileName(_input), Hash(rom), titleId, GbcCartridgeHeader.Read(rom),
                    "Source-owned initial scrolling backgrounds; live HUD, objects, animation, map mutation and collision behavior remain outside this export",
                    rasterPolicy, dictionaryPolicy, catalog, _rasters, _artifacts),
                GbcThps12LevelsExportJsonContext.Default.Manifest));
            var materialized = new List<(string Path, byte[] Bytes)>();
            long total = 0;
            foreach (var item in _planned)
            {
                _token.ThrowIfCancellationRequested();
                var bytes = item.Content();
                total += bytes.Length;
                if (total > 32 * 1024 * 1024)
                {
                    throw new InvalidDataException("GBC level export exceeds 32 MiB");
                }

                materialized.Add((item.Path, bytes));
            }

            foreach (var item in materialized)
            {
                _sources.RejectAliases(item.Path);
            }

            foreach (var item in materialized)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, _sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), _token);
            }

            AnsiConsole.MarkupLine(
                $"Exported [green]{_rasters.Count}[/] initial GBC level backgrounds to [green]{Markup.Escape(_root)}[/]");
        }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

internal static partial class GbcThps12LevelsExport
{
    internal static int ExecuteThps1(string input, string? outputDirectory, byte[] rom, CancellationToken token)
    {
        var catalog = GbcThps1LevelCatalog.Load(rom, token);
        var batch = new Batch(input, outputDirectory, token);
        foreach (var level in catalog.Levels)
        {
            var index = level.Index;
            var stem = $"level_{index:D2}";
            batch.Add(stem + "/descriptor.bin", "scrollingMapDescriptor", index, null, () => catalog.ReadDescriptor(index));
            batch.Add(stem + "/chunk-grid.bin", "rowMajorChunkGrid", index, null, () => catalog.ReadGrid(index));
            batch.Add(stem + "/chunk-far-pointers.bin", "chunkFarPointerPrefix", index, null, () => catalog.ReadChunkPointerTable(index));
            batch.Add(stem + "/metatile-dictionary-prefix.bin", "metatileDictionaryRequiredPrefix", index, null,
                () => catalog.ReadMetatileDictionary(index));
            batch.Add(stem + "/tiles.bin", "expandedTileIndices", index, null, () => catalog.ReadTileIndices(index));
            batch.Add(stem + "/attributes.bin", "expandedAttributes", index, null, () => catalog.ReadAttributes(index));
            batch.Add(stem + "/palette-raw-rgb555.bin", "rawRomPalette", index, null, () => catalog.ReadRawPalette(index));
            batch.Add(stem + "/palette-effective-rgb555.bin", "nativeFullBrightnessRepackedPalette", index, null,
                () => catalog.ReadEffectivePalette(index));
            batch.Add(stem + "/script.bin", "nativeStageSetupScript", index, null, () => catalog.ReadScript(index));
            foreach (var chunk in level.Chunks)
            {
                var chunkIndex = chunk.Index;
                batch.Add($"{stem}/chunk_{chunkIndex:D2}.bin", "splitPlaneMetatileChunk", index, chunkIndex,
                    () => catalog.ReadChunk(index, chunkIndex));
            }
            for (var order = 0; order < level.Transfers.Count; order++)
            {
                var transferIndex = level.Transfers[order].Index;
                batch.Add($"{stem}/upload_{order:D2}_transfer_{transferIndex:D3}.bin", "orderedTileUpload", index, order,
                    () => catalog.ReadTransferSource(index, transferIndex));
            }
            for (var order = 0; order < level.SelectorEvidence.Count; order++)
            {
                var evidence = level.SelectorEvidence[order];
                batch.Add($"{stem}/evidence_{order:D2}.bin", "nativeSelectorEvidence", index, order,
                    () => Convert.FromHexString(evidence.Hex));
            }
            batch.AddRaster(index, stem + "/background.png", () => catalog.RenderBackground(index, token));
        }
        batch.Publish(rom, "thps-gbc", GbcThps1LevelCatalog.RasterPolicy,
            GbcThps1LevelCatalog.DictionaryExtentPolicy,
            JsonSerializer.SerializeToElement(catalog, GbcThps1LevelsExportJsonContext.Default.GbcThps1LevelCatalog));
        return 0;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcThps1LevelCatalog))]
internal sealed partial class GbcThps1LevelsExportJsonContext : JsonSerializerContext;

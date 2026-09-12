using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

public static partial class GbcBitmapsCommand
{
    private static JsonElement ExportExtraScrolling(GbcThps1ExtraScrollingCatalog catalog,
        Action<string, Func<byte[]>> add, CancellationToken token)
    {
        var sources = new Dictionary<GbcThps1LevelCatalog.Source, ExtraScrollingSource>();
        foreach (var background in catalog.Backgrounds)
        {
            token.ThrowIfCancellationRequested();
            var index = background.Index;
            var stem = $"extra-scrolling/{background.Name}";
            add(stem + "/tiles.bin", () => catalog.ReadTileIndices(index));
            add(stem + "/attributes.bin", () => catalog.ReadAttributes(index));
            add(stem + "/palette.raw.bin", () => catalog.ReadRawPalette(index));
            add(stem + "/palette.bin", () => catalog.ReadEffectivePalette(index));
            add(stem + "/physical-vram.bin", () => catalog.ReadVram(index));
            Source(background.Descriptor);
            Source(background.Grid);
            Source(background.ChunkPointerTable);
            Source(background.MetatileDictionary);
            Source(background.AuxiliaryRoot);
            Source(background.Palette.Pointer);
            Source(background.Palette.RawSource);
            foreach (var evidence in background.SelectorEvidence) Source(evidence.Source);
            foreach (var chunk in background.Chunks)
            {
                Source(chunk.Pointer);
                Source(chunk.Data);
            }
            foreach (var transfer in background.Transfers)
            {
                Source(transfer.Descriptor);
                Source(transfer.Data);
            }
        }
        return JsonSerializer.SerializeToElement(new ExtraScrollingMetadata(
            "Complete authored scrolling maps 6/7/8, with source-selected graphics and full-brightness palette repacking. This does not advance camera movement or compose live sprites/overlays.",
            catalog.Backgrounds, sources.Values.ToArray()), GbcExtraScrollingJsonContext.Default.ExtraScrollingMetadata);

        void Source(GbcThps1LevelCatalog.Source source)
        {
            if (sources.ContainsKey(source)) return;
            var path = $"extra-scrolling/sources/rom-{source.Bank:x2}-{source.Address:x4}-{source.Bytes}.bin";
            add(path, () => catalog.ReadSource(source));
            sources.Add(source, new ExtraScrollingSource(source, path));
        }
    }

    internal sealed record ExtraScrollingSource(GbcThps1LevelCatalog.Source Source, string Path);
    internal sealed record ExtraScrollingMetadata(string RasterPolicy,
        IReadOnlyList<GbcThps1ExtraScrollingCatalog.Background> Backgrounds, IReadOnlyList<ExtraScrollingSource> Sources);
}

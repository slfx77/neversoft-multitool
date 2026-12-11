using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

/// <summary>THPS3 native source ownership; shared command owns bounded publication.</summary>
internal static class GbcSpritesThps3Export
{
    internal const string ExportSelectionPolicy =
        "Every PNG uses flip 0 and its default source group palette. --clothing must be 0, a compatibility value without a THPS3 clothing-selector meaning. Explicit player palette rendering is available through the Core API; its 135 source variants remain exported regardless of raster selection";

    internal static GbcSpritesCommand.TitlePlan Plan(byte[] rom, GbcSpritesCommand.Selection selection,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (selection.ClothingIndex != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "THPS3 --clothing must be 0");
        }

        if (selection is { FrameIndex: not null, ContextIndex: null })
        {
            throw new ArgumentException("--frame requires --context");
        }

        var playerPalette = selection.CharacterIndex.HasValue || selection.MenuLevelIndex.HasValue;
        if (playerPalette && selection is not
            { CharacterIndex: >= 0 and <= 14, MenuLevelIndex: >= 0 and <= 8, ContextIndex: 0 or 1 })
        {
            throw new ArgumentException("THPS3 player palettes require --character 0..14, --menu-level 0..8, and --context 0 or 1");
        }

        var catalog = GbcThps3SpriteCatalog.Load(rom, token);
        if (selection.ContextIndex is { } selectedContext && (uint)selectedContext >= catalog.Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "THPS3 context must be 0..5; group 6 runtime text remains separate");
        }

        if (selection.FrameIndex is { } selectedFrame &&
            catalog.Contexts[selection.ContextIndex!.Value].Frames
                .All(frame => frame.SourceFrameIndex != selectedFrame))
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "Frame must be a source frame ID in the selected THPS3 group");
        }

        var files = new List<GbcSpritesCommand.Planned>();
        var raw = new SortedDictionary<(int Offset, int Bytes), GbcThps3SpriteCatalog.Source>();
        var decoded = new List<GbcSpritesCommand.DecodedArtExport>();
        var decodedFrames = new List<DecodedFrame>();
        var packedPalettes = new List<PackedPalette>();
        var rasters = new List<GbcSpritesCommand.Raster>();
        var balance = new SharedDecodedUpload(catalog.BalanceUpload, "art/shared/balance_upload.2bpp.bin",
            catalog.BalanceUpload.DecodedBytes, catalog.BalanceUpload.DecodedSha256);
        files.Add(new GbcSpritesCommand.Planned(balance.Path, "decodedSharedInitializerUpload",
            catalog.ReadBalanceUpload));
        foreach (var table in catalog.SourceTables)
        {
            Collect(table.Source);
        }

        foreach (var evidence in catalog.Evidence)
        {
            Collect(evidence.Source);
        }

        foreach (var group in catalog.Groups)
        {
            Collect(group.RootPointer);
            Collect(group.Table);
            Collect(group.Palette.RootPointer);
            if (group.CompressionSelector is { } selector)
            {
                Collect(selector);
            }

            if (group.Palette.StoredSource is { } palette)
            {
                Collect(palette);
            }

            foreach (var reference in group.Frames)
            {
                Collect(reference.Pointer);
                if (reference.Template is { } template)
                {
                    Collect(template.Source);
                }

                if (reference.Art is { } art)
                {
                    Collect(art.StoredSource);
                }
            }
        }

        foreach (var template in catalog.Templates)
        {
            Collect(template.Source);
        }

        foreach (var table in catalog.PlayerPaletteTables)
        {
            Collect(table.Pointer);
            Collect(table.Source);
        }

        foreach (var palette in catalog.PlayerPaletteVariants)
        {
            Collect(palette.Source);
            Collect(palette.InitialPlayerGroupSelectorSource);
            var path =
                $"palettes/players/level_{palette.MenuLevelIndex:D2}/character_{palette.CharacterIndex:D2}.rgb555.bin";
            packedPalettes.Add(new PackedPalette("playerSourceVariant", null, palette.MenuLevelIndex,
                palette.CharacterIndex, palette.Source, path, palette.PackedBytes, palette.PackedSha256));
            files.Add(new GbcSpritesCommand.Planned(path, "packedPlayerSourcePalette",
                () => catalog.ReadPalette(0, palette.CharacterIndex, palette.MenuLevelIndex)));
        }

        foreach (var context in catalog.Contexts)
        {
            var path = $"palettes/groups/{context.Name}.default-rgb555.bin";
            var size = context.Palette.PaletteCount!.Value * 8;
            packedPalettes.Add(new PackedPalette("defaultGroup", context.GroupIndex, null, null,
                context.Palette.StoredSource!, path, size, context.Palette.PackedSha256!));
            files.Add(new GbcSpritesCommand.Planned(path, "packedDefaultGroupPalette",
                () => catalog.ReadPalette(context.Index)));
            foreach (var frame in context.Frames)
            {
                var art = frame.Reference.Art!;
                var artPath = $"art/{context.Name}/{frame.Name}.2bpp.bin";
                var descriptorOffset = frame.Reference.Template!.Source.RomOffset;
                decoded.Add(new GbcSpritesCommand.DecodedArtExport(descriptorOffset, artPath, art.DecodedBytes,
                    art.DecodedSha256));
                decodedFrames.Add(new DecodedFrame(context.Index, frame.Index, descriptorOffset, artPath,
                    art.DecodedBytes, art.DecodedSha256));
                files.Add(new GbcSpritesCommand.Planned(artPath, "decodedSequentialPieceArt",
                    () => catalog.ReadDecodedArt(context.Index, frame.Index)));
            }
        }

        var rawSources = raw.Values.Select(source => new GbcSpritesCommand.SourceExport(source.RomOffset, source.Bytes,
            $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin", source.Sha256)).ToArray();
        foreach (var source in raw.Values)
        {
            files.Add(new GbcSpritesCommand.Planned($"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin",
                "sourceRomRegion", () => catalog.ReadSource(source)));
        }

        var paletteDirectory = playerPalette
            ? FormattableString.Invariant($"player_palette/level_{selection.MenuLevelIndex:D2}/character_{selection.CharacterIndex:D2}")
            : "default_palette";
        var selectedCount = 0;
        foreach (var context in catalog.Contexts.Where(context =>
                     selection.ContextIndex is null || context.Index == selection.ContextIndex))
        {
            foreach (var frame in context.Frames.Where(frame =>
                     selection.FrameIndex is null || frame.SourceFrameIndex == selection.FrameIndex))
            {
                var path = $"frames/{context.Name}/{paletteDirectory}/{frame.Name}.png";
                selectedCount++;
                files.Add(new GbcSpritesCommand.Planned(path, "sourceBoundSpriteFrame", () =>
                {
                    var image = catalog.RenderFrameTransformed(context.Index, frame.Index,
                        characterIndex: selection.CharacterIndex, menuLevelIndex: selection.MenuLevelIndex, token: token);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.Pixels.Span.CopyTo(rgba);
                    var png = ImageWriter.WritePngToMemory(image.Width, image.Height, rgba);
                    rasters.Add(new GbcSpritesCommand.Raster(context.Index, frame.Index, 0, path, image.Width, image.Height,
                        frame.PixelOriginOffsetX, frame.PixelOriginOffsetY, frame.ObjectAnchorX, frame.ObjectAnchorY,
                        Hash(rgba), Hash(png), frame.SourceFrameIndex));
                    return png;
                }));
            }
        }

        var selectionPolicy = playerPalette
            ? "Selected PNGs use flip 0 and the original player palette for the requested menu level and character. --clothing must be 0"
            : ExportSelectionPolicy;
        var metadata = JsonSerializer.SerializeToElement(new Metadata(catalog.RomSha256, selectionPolicy,
                GbcThps3SpriteCatalog.PalettePolicy, GbcThps3SpriteCatalog.CompressionPolicy
                                                     + " Group 5 instead owns one shared native 0E2A terminated back-reference upload: 86 stored bytes produce 160 decoded bytes, followed by explicit frame slices. Its original per-frame art pointers remain zero",
                "No source-owned actor/controller timeline is inferred. Group 5 uses the original initializer's shared 0E2A upload and explicit decoded frame slices, retaining zero per-frame art pointers. Group 6 refers to runtime WRAM frame and palette data and remains inspection metadata",
                catalog.Contexts, catalog.Groups, catalog.Templates, catalog.PlayerPaletteTables,
                catalog.PlayerPaletteVariants,
                catalog.SourceTables, catalog.Evidence, decodedFrames, packedPalettes, balance),
            GbcSpritesThps3JsonContext.Default.Metadata);
        return new GbcSpritesCommand.TitlePlan("thps3-gbc",
            "Selected isolated rasters from 3392 source-bound frames in six groups. All seven groups' metadata, original source regions, decoded art, shared balance upload and 135 raw player palette variants remain exported regardless of selection. Group 6 runtime text remains separate; no complete gameplay scene or timeline is asserted",
            GbcThps3SpriteCatalog.RasterPolicy, GbcThps3SpriteCatalog.AnchorPolicy,
            GbcThps3SpriteCatalog.TimelinePolicy,
            catalog.Contexts.Count, GbcThps3SpriteCatalog.RenderableFrameCount, selectedCount, metadata, rawSources,
            decoded, [], files, rasters);

        void Collect(GbcThps3SpriteCatalog.Source source)
        {
            token.ThrowIfCancellationRequested();
            if (!raw.TryAdd((source.RomOffset, source.Bytes), source) &&
                raw[(source.RomOffset, source.Bytes)] != source)
            {
                throw new InvalidDataException("Conflicting owners for a THPS3 sprite source ROM region");
            }
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record DecodedFrame(
        int ContextIndex,
        int FrameIndex,
        int TemplateOffset,
        string Path,
        int Bytes,
        string Sha256);

    internal sealed record PackedPalette(
        string Kind,
        int? GroupIndex,
        int? MenuLevelIndex,
        int? CharacterIndex,
        GbcThps3SpriteCatalog.Source StoredSource,
        string Path,
        int Bytes,
        string Sha256);

    internal sealed record SharedDecodedUpload(
        GbcThps3SpriteCatalog.SharedUpload Source,
        string Path,
        int Bytes,
        string Sha256);

    internal sealed record Metadata(
        string RomSha256,
        string SelectionPolicy,
        string PalettePolicy,
        string CompressionPolicy,
        string ScriptPolicy,
        IReadOnlyList<GbcThps3SpriteCatalog.Context> Contexts,
        IReadOnlyList<GbcThps3SpriteCatalog.Group> Groups,
        IReadOnlyList<GbcThps3SpriteCatalog.FrameTemplate> Templates,
        IReadOnlyList<GbcThps3SpriteCatalog.PlayerPaletteTable> PlayerPaletteTables,
        IReadOnlyList<GbcThps3SpriteCatalog.PlayerPaletteVariant> PlayerPaletteVariants,
        IReadOnlyList<GbcThps3SpriteCatalog.SourceTable> SourceTables,
        IReadOnlyList<GbcThps3SpriteCatalog.SourceEvidence> Evidence,
        IReadOnlyList<DecodedFrame> DecodedFrames,
        IReadOnlyList<PackedPalette> PackedPalettes,
        SharedDecodedUpload BalanceUpload);
}

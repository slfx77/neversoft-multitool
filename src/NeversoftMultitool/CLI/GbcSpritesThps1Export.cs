using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.CLI;

/// <summary>THPS1 source ownership and raster plan; shared command owns safe publication.</summary>
internal static class GbcSpritesThps1Export
{
    internal static GbcSpritesCommand.TitlePlan Plan(byte[] rom, GbcSpritesCommand.Selection selection,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var catalog = GbcThps1SpriteCatalog.Load(rom, token);
        if (selection is { FrameIndex: not null, ContextIndex: null })
        {
            throw new ArgumentException("--frame requires --context");
        }

        if (selection.ContextIndex is { } selectedContext && (uint)selectedContext >= catalog.Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "THPS1 context must be 0..6");
        }

        var selectedContexts = catalog.Contexts
            .Where(context => selection.ContextIndex is null || context.Index == selection.ContextIndex).ToArray();
        if (selectedContexts.Any(context => (uint)selection.ClothingIndex >= context.ClothingCount))
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "THPS1 artwork contexts0..3 accept appearance0..9; menu contexts4..6 have only their bound palette0. Select an artwork context to use a nonzero appearance");
        }

        if (selection.FrameIndex is { } selectedFrame &&
            selectedContexts[0].Frames.All(frame => frame.SourceFrameIndex != selectedFrame))
        {
            throw new ArgumentOutOfRangeException(nameof(selection),
                "Frame must be an available source frame selector in the selected THPS1 context; menu source IDs differ from local list indices");
        }

        var files = new List<GbcSpritesCommand.Planned>();
        var raw = new SortedDictionary<(int Offset, int Bytes), GbcThps1SpriteCatalog.Source>();
        var palettes = new List<GbcSpritesCommand.PaletteExport>();
        var rasters = new List<GbcSpritesCommand.Raster>();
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
            Collect(group.Source);
            foreach (var frame in group.Frames)
            {
                Collect(frame.Pointer);
            }
        }

        foreach (var template in catalog.Templates)
        {
            Collect(template.Source);
        }

        foreach (var template in catalog.ObjectTemplates)
        {
            Collect(template.Pointer);
            Collect(template.Source);
        }

        foreach (var context in catalog.Contexts)
        {
            foreach (var evidence in context.BindingEvidence)
            {
                Collect(evidence.Source);
            }
        }

        foreach (var table in catalog.ArtTables)
        {
            Collect(table.Source);
            foreach (var record in table.Records)
            {
                Collect(record.StoredSource);
                foreach (var source in new[]
                             { record.Descriptor, record.BasePointer, record.OffsetPointer, record.DestinationPointer }
                         .OfType<GbcThps1SpriteCatalog.Source>())
                {
                    Collect(source);
                }
            }
        }

        foreach (var palette in catalog.Palettes)
        {
            Collect(palette.RawSource);
            var path =
                $"palettes/context_{palette.ContextIndex:D2}/clothing_{palette.ClothingIndex}.effective-rgb555.bin";
            palettes.Add(new GbcSpritesCommand.PaletteExport(null, palette.ClothingIndex, path, palette.Bytes,
                palette.EffectiveSha256, palette.ContextIndex));
            files.Add(new GbcSpritesCommand.Planned(path, "nativeEffectiveObjectPalette",
                () => catalog.ReadEffectivePalette(palette.ContextIndex, palette.ClothingIndex)));
        }

        foreach (var clip in catalog.ScriptClips)
        {
            Collect(clip.Pointer);
            Collect(clip.Source);
            foreach (var command in clip.Commands)
            {
                Collect(command.Source);
            }
        }

        var rawSources = raw.Values.Select(source => new GbcSpritesCommand.SourceExport(source.RomOffset, source.Bytes,
            $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin", source.Sha256)).ToArray();
        foreach (var source in raw.Values)
        {
            var path = $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin";
            files.Add(new GbcSpritesCommand.Planned(path, "sourceRomRegion", () => catalog.ReadSource(source)));
        }

        var selectedCount = 0;
        foreach (var context in selectedContexts)
        {
            foreach (var frame in context.Frames.Where(frame =>
                     selection.FrameIndex is null || frame.SourceFrameIndex == selection.FrameIndex))
            {
                // Identifier preserves palette-add variants. A source selector may
                // select several such variants in a future verified context.
                var path = $"frames/{context.Name}/clothing_{selection.ClothingIndex}/{frame.Name}.png";
                selectedCount++;
                files.Add(new GbcSpritesCommand.Planned(path, "sourceBoundSpriteFrame", () =>
                {
                    using var image = catalog.RenderFrame(context.Index, frame.Index, selection.ClothingIndex, token);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.CopyPixelDataTo(rgba);
                    using var encoded = new MemoryStream();
                    PngExporter.WriteImage(image, encoded, CancellationToken.None);
                    var png = encoded.ToArray();
                    rasters.Add(new GbcSpritesCommand.Raster(context.Index, frame.Index, selection.ClothingIndex, path,
                        image.Width, image.Height,
                        frame.PixelOriginOffsetX, frame.PixelOriginOffsetY, frame.ObjectAnchorX, frame.ObjectAnchorY,
                        Hash(rgba), Hash(png), frame.SourceFrameIndex));
                    return png;
                }));
            }
        }

        var metadata =
            JsonSerializer.SerializeToElement(catalog, GbcSpritesThps1JsonContext.Default.GbcThps1SpriteCatalog);
        return new GbcSpritesCommand.TitlePlan("thps-gbc",
            "Selected isolated rasters from386 source-bound frames in7 contexts. All493 source frame selectors,156 piece templates,50 object templates,364 dynamic artwork ranges, three static art bindings,43 effective palettes and five bounded script clips remain exported regardless of image selection. Group2 is inspection-only; no authored art/palette binding, complete scene or timeline simulation is asserted",
            GbcThps1SpriteCatalog.RasterPolicy, GbcThps1SpriteCatalog.AnchorPolicy,
            GbcThps1SpriteCatalog.TimelinePolicy,
            catalog.Contexts.Count, GbcThps1SpriteCatalog.RenderableFrameCount, selectedCount, metadata, rawSources,
            [], palettes, files, rasters);

        void Collect(GbcThps1SpriteCatalog.Source source)
        {
            token.ThrowIfCancellationRequested();
            if (!raw.TryAdd((source.RomOffset, source.Bytes), source) &&
                raw[(source.RomOffset, source.Bytes)] != source)
            {
                throw new InvalidDataException("Conflicting owners for a THPS1 sprite source ROM region");
            }
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}

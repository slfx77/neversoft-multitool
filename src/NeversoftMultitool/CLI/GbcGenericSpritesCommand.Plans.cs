using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Effects = NeversoftMultitool.Core.Formats.Gbc.GbcThps1GenericSpriteCatalog;
using Generic = NeversoftMultitool.Core.Formats.Gbc.GbcThps2GenericSpriteCatalog;
using Menus = NeversoftMultitool.Core.Formats.Gbc.GbcThps2Kind1MenuCatalog;
using Template2 = NeversoftMultitool.Core.Formats.Gbc.GbcThps1Template2SpriteCatalog;
using Widgets = NeversoftMultitool.Core.Formats.Gbc.GbcThps2Kind1WidgetCatalog;

namespace NeversoftMultitool.CLI;

public static partial class GbcGenericSpritesCommand
{
    private static TitlePlan CreatePlan(byte[] rom, CancellationToken token) => Hash(rom) switch
    {
        Effects.SupportedSha256 => CreateEffectsPlan(rom, token),
        Generic.SupportedSha256 => CreateThps2Plan(rom, token),
        _ => throw new InvalidDataException("Unverified THPS1/2 generic sprite cartridge")
    };

    private static TitlePlan CreateEffectsPlan(byte[] rom, CancellationToken token)
    {
        var catalog = Effects.Load(rom, token);
        var template2 = Template2.Load(rom, token);
        var previews = new List<PreviewPlan>();
        foreach (var frame in catalog.Frames)
        {
            token.ThrowIfCancellationRequested();
            var box = frame.SourceBounds;
            previews.Add(new PreviewPlan(previews.Count, frame.FrameIndex, frame.Group, null, "SourceEffect",
                null, null, false, new Bounds(box.Left, box.Top, box.Width, box.Height), 0, Effects.DestinationAddress,
                "fixedEffectPalette", "originalEffectTileUpload", catalog.ReadPalette, catalog.ReadTileUpload,
                () => catalog.ReadNormalizedOam(frame.FrameIndex), ct => catalog.RenderFrame(frame.FrameIndex, ct)));
        }
        if (previews.Count != 4) throw new InvalidDataException("THPS1 initializer-4 context catalog changed");
        foreach (var frame in template2.Frames)
        {
            token.ThrowIfCancellationRequested();
            var box = frame.SourceBounds;
            // This preview exports the consumed 64-byte subrange of transfer 4, beginning at 8480.
            previews.Add(new PreviewPlan(previews.Count, frame.FrameIndex, frame.Group, null, "SourceEffect",
                null, null, false, new Bounds(box.Left, box.Top, box.Width, box.Height), 0, Template2.DestinationAddress,
                "fixedEffectPalette", "originalEffectTileUpload", template2.ReadPalette, template2.ReadTileUpload,
                () => template2.ReadNormalizedOam(frame.FrameIndex), ct => template2.RenderFrame(frame.FrameIndex, ct)));
        }
        if (previews.Count != 5) throw new InvalidDataException("THPS1 generic context catalog changed");
        var metadata = AppendCatalog(
            JsonSerializer.SerializeToElement(catalog, GbcGenericEffectsJsonContext.Default.GbcThps1GenericSpriteCatalog),
            "template2", JsonSerializer.SerializeToElement(template2, GbcGenericTemplate2JsonContext.Default.GbcThps1Template2SpriteCatalog));
        var sources = catalog.Sources.Select(source => new OriginalSource(Metadata(source), catalog.ReadSource(source)))
            .Concat(template2.Sources.Select(source => new OriginalSource(Metadata(source), template2.ReadSource(source))));
        return new TitlePlan("thps1-gbc",
            "Four source-bound THPS1 group-0 effect frames7..10 selected by initializer4 and script13, plus frame6 selected by initializer2 and script5. Other generic groups and frames remain outside this catalog.",
            "Contexts0..3 follow group0 source frames7..10 with fixed palette7. Context4 appends initializer2 frame6 with fixed palette6. All have null character/clothing. NativeGroup preserves the original group separately from the preview index.",
            Effects.PreviewPolicy + " " + Template2.PreviewPolicy + " " + Template2.TileUploadPolicy,
            Effects.PalettePolicy + " " + Template2.PalettePolicy,
            Effects.VisibilityPolicy + " " + Template2.VisibilityPolicy,
            metadata, DeduplicateSources(sources, token), previews.AsReadOnly());
    }

    private static TitlePlan CreateThps2Plan(byte[] rom, CancellationToken token)
    {
        var catalog = Generic.Load(rom, token);
        var widgets = Widgets.Load(rom, token);
        var menus = Menus.Load(rom, token);
        var previews = new List<PreviewPlan>();
        foreach (var frame in catalog.Frames)
        {
            var menu = frame.Family == Generic.Family.MenuIcons;
            for (var paletteIndex = 0; paletteIndex < (menu ? 1 : 39); paletteIndex++)
            {
                token.ThrowIfCancellationRequested();
                var character = paletteIndex / 3;
                var clothing = paletteIndex % 3;
                var box = frame.SourceBounds;
                previews.Add(new PreviewPlan(previews.Count, frame.FrameIndex, null, 0, frame.Family.ToString(),
                    menu ? null : character, menu ? null : clothing, frame.IsEmpty,
                    new Bounds(box.Left, box.Top, box.Width, box.Height), 0, menu ? 0x8000 : 0x8200,
                    menu ? "fixedMenuPalette" : "composedHudPalette", menu ? "decodedMenuTileUpload" : "originalHudTileUpload",
                    () => catalog.ReadPalette(frame.FrameIndex, character, clothing),
                    () => catalog.ReadTileUpload(frame.FrameIndex), () => catalog.ReadNormalizedOam(frame.FrameIndex),
                    ct => catalog.RenderFrame(frame.FrameIndex, character, clothing, ct)));
            }
        }
        if (previews.Count != 200) throw new InvalidDataException("THPS2 kind-0 context catalog changed");
        foreach (var frame in widgets.Frames)
        {
            token.ThrowIfCancellationRequested();
            var box = frame.SourceBounds;
            previews.Add(new PreviewPlan(previews.Count, frame.FrameIndex, null, frame.Kind, "MenuWidgets", null, null,
                false, new Bounds(box.Left, box.Top, box.Width, box.Height), frame.DestinationBank, frame.DestinationAddress,
                "fixedWidgetPalette", "originalWidgetTileUpload", widgets.ReadPalette,
                () => widgets.ReadTileUpload(frame.FrameIndex), () => widgets.ReadNormalizedOam(frame.FrameIndex),
                ct => widgets.RenderFrame(frame.FrameIndex, ct)));
        }
        if (previews.Count != 202) throw new InvalidDataException("THPS2 prior generic context catalog changed");
        foreach (var frame in menus.Frames)
        {
            token.ThrowIfCancellationRequested();
            var options = frame.Family == Menus.Family.Options;
            var box = frame.SourceBounds;
            previews.Add(new PreviewPlan(previews.Count, frame.FrameIndex, null, frame.Kind,
                options ? "OptionsMenu" : "ProgressScreen", null, null, false,
                new Bounds(box.Left, box.Top, box.Width, box.Height), frame.DestinationBank, frame.DestinationAddress,
                options ? "fixedOptionsPalette" : "fixedProgressPalette", "originalMenuTileUpload",
                () => menus.ReadPalette(frame.FrameIndex), () => menus.ReadTileUpload(frame.FrameIndex),
                () => menus.ReadNormalizedOam(frame.FrameIndex), ct => menus.RenderFrame(frame.FrameIndex, ct)));
        }
        if (previews.Count != 217) throw new InvalidDataException("THPS2 generic context catalog changed");
        var metadata = new CatalogMetadata(catalog.Frames, catalog.PaletteContexts, catalog.SourceEvidence,
            catalog.MenuCompressedSource, catalog.MenuTransfer, catalog.MenuPalette, catalog.HudTileSource,
            catalog.HudTransfer, catalog.MenuDecodedSha256,
            JsonSerializer.SerializeToElement(widgets, GbcGenericWidgetsJsonContext.Default.GbcThps2Kind1WidgetCatalog),
            JsonSerializer.SerializeToElement(menus, GbcGenericMenusJsonContext.Default.GbcThps2Kind1MenuCatalog));
        var sources = catalog.Sources.Select(source => new OriginalSource(Metadata(source), catalog.ReadSource(source)))
            .Concat(widgets.Sources.Select(source => new OriginalSource(Metadata(source), widgets.ReadSource(source))))
            .Concat(menus.Sources.Select(source => new OriginalSource(Metadata(source), menus.ReadSource(source))));
        return new TitlePlan("thps2-gbc",
            "Ten source-bound THPS2 kind-0 frames: five menu icons with a fixed palette and five HUD templates across13 characters and3 clothing choices; plus two kind-1 widgets from the map18 display script, thirteen options frames and two progress markers. Other generic frames and runtime C402 text are outside this catalog.",
            "Contexts0..199 retain source frame indices0,1,3,4,6,7,8,9,10,11. Each HUD frame expands character0..12 then clothing0..2; each menu frame has one fixed context. Contexts200/201 append kind1 frames40/39 in creator order. Contexts202..214 append options frames25..37 and contexts215/216 append progress frames41/42. All kind1 contexts have null character/clothing. NativeKind preserves the original kind separately from the preview index.",
            Generic.PreviewPolicy + " " + Widgets.PreviewPolicy + " " + Menus.PreviewPolicy,
            Generic.PalettePolicy + " Kind1 widgets use fixed OBJ palette22; no current fade state is inferred. " + Menus.PalettePolicy,
            Generic.VisibilityPolicy + " " + Widgets.VisibilityPolicy + " " + Widgets.InitialFieldsPolicy + " " + Menus.VisibilityPolicy,
            JsonSerializer.SerializeToElement(metadata, GbcGenericThps2JsonContext.Default.CatalogMetadata),
            DeduplicateSources(sources, token), previews.AsReadOnly());
    }

    private static JsonElement AppendCatalog(JsonElement original, string name, JsonElement addition)
    {
        if (original.ValueKind != JsonValueKind.Object || original.TryGetProperty(name, out _))
            throw new InvalidDataException("Generic catalog metadata extension conflicts with an existing field");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in original.EnumerateObject()) property.WriteTo(writer);
            writer.WritePropertyName(name);
            addition.WriteTo(writer);
            writer.WriteEndObject();
        }
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static IReadOnlyList<OriginalSource> DeduplicateSources(IEnumerable<OriginalSource> sources,
        CancellationToken token)
    {
        var unique = new Dictionary<(int Offset, int Bytes), OriginalSource>();
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var key = (source.Metadata.RomOffset, source.Metadata.Bytes);
            if (unique.TryGetValue(key, out var existing))
            {
                if (existing.Metadata != source.Metadata || !existing.Bytes.AsSpan().SequenceEqual(source.Bytes))
                    throw new InvalidDataException("Conflicting generic sprite source ownership");
            }
            else unique.Add(key, source);
        }
        return Array.AsReadOnly(unique.Values.OrderBy(source => source.Metadata.RomOffset)
            .ThenBy(source => source.Metadata.Bytes).ToArray());
    }

    private static SourceMetadata Metadata(Effects.Source source) =>
        new(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    private static SourceMetadata Metadata(Generic.Source source) =>
        new(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    private static SourceMetadata Metadata(Widgets.Source source) =>
        new(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    private static SourceMetadata Metadata(Template2.Source source) =>
        new(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    private static SourceMetadata Metadata(Menus.Source source) =>
        new(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);

    private sealed record OriginalSource(SourceMetadata Metadata, byte[] Bytes);
    private sealed record PreviewPlan(int Index, int FrameIndex, int? NativeGroup, int? NativeKind, string Family,
        int? Character, int? Clothing, bool IsEmpty, Bounds SourceBounds, int VramBank, int VramAddress,
        string PaletteKind, string TileKind, Func<byte[]> ReadPalette, Func<byte[]> ReadTiles, Func<byte[]> ReadOam,
        Func<CancellationToken, Image<Rgba32>> Render);
    private sealed record TitlePlan(string TitleId, string Scope, string ContextPolicy, string PreviewPolicy,
        string PalettePolicy, string VisibilityPolicy, JsonElement Catalog,
        IReadOnlyList<OriginalSource> Sources, IReadOnlyList<PreviewPlan> Previews);
    internal sealed record CatalogMetadata(IReadOnlyList<Generic.Frame> Frames,
        IReadOnlyList<Generic.PaletteContext> PaletteContexts, IReadOnlyList<Generic.Evidence> SourceEvidence,
        Generic.Source MenuCompressedSource, Generic.Source MenuTransfer, Generic.Source MenuPalette,
        Generic.Source HudTileSource, Generic.Source HudTransfer, string MenuDecodedSha256, JsonElement Widgets, JsonElement Menus);
}

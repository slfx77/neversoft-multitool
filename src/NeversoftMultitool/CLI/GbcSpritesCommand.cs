using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports verified source sprite frames and complete source-owner metadata.</summary>
public static class GbcSpritesCommand
{
    // Thousands of source records and their owner graph are preserved even for
    // a selected raster. The complete batch remains bounded before publication.
    internal const int ExportByteLimit = 128 * 1024 * 1024;

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.input.Help") };
        var context = new Option<int?>("--context")
        { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.context.Help") };
        var frame = new Option<int?>("--frame")
        { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.frame.Help") };
        var clothing = new Option<int>("--clothing")
        {
            Description =
                CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.clothing.Help")
        };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.output.Help") };
        var character = new Option<int?>("--character") { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.character.Help") };
        var menuLevel = new Option<int?>("--menu-level") { Description = CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.menuLevel.Help") };
        var command = new Command("gbc-sprites",
            CliHelp.Get("CLI.Help.GbcSpritesCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(context);
        command.Options.Add(frame);
        command.Options.Add(clothing);
        command.Options.Add(output);
        command.Options.Add(character);
        command.Options.Add(menuLevel);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output),
                result.GetValue(context), result.GetValue(frame), result.GetValue(clothing),
                result.GetValue(character), result.GetValue(menuLevel), token));
        });
        return command;
    }

    internal static int Execute(string input, string? outputDirectory, int? contextIndex = null,
        int? frameIndex = null, int clothingIndex = 0, int? characterIndex = null, int? menuLevelIndex = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (frameIndex.HasValue && !contextIndex.HasValue)
            {
                throw new ArgumentException("--frame requires --context");
            }

            if (contextIndex < 0 || frameIndex < 0 || clothingIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(contextIndex),
                    "Context/frame IDs and clothing must be nonnegative");
            }

            using var inputStream = GbcCartridgeInput.Open(input, token);
            if (inputStream.Length is < 32768 or > GbcCartridgeHeader.MaximumRomBytes)
            {
                throw new InvalidDataException("GBC cartridge exceeds its 8 MiB bound");
            }

            var rom = new byte[(int)inputStream.Length];
            inputStream.ReadExactly(rom);
            var header = GbcCartridgeHeader.Read(rom);
            var selection = new Selection(contextIndex, frameIndex, clothingIndex, characterIndex, menuLevelIndex);
            // Add subsequent verified titles here with their own title plan and
            // JsonContext; the common export and publication path stays shared.
            var plan = rom switch
            {
                _ when characterIndex.HasValue || menuLevelIndex.HasValue => GbcSpritesThps3Export.Plan(rom, selection, token),
                _ when GbcThps1SpriteCatalog.IsSupported(rom) => GbcSpritesThps1Export.Plan(rom, selection, token),
                _ when GbcThps2SpriteCatalog.IsSupported(rom) => PlanThps2(rom, selection, token),
                _ when GbcThps3SpriteCatalog.IsSupported(rom) => GbcSpritesThps3Export.Plan(rom, selection, token),
                _ => throw new InvalidDataException("No verified source sprite catalog for this GBC cartridge")
            };
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-sprites"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var artifacts = new List<Artifact>();
            var planned = new List<(string Path, string Relative, string Kind, Func<byte[]> Content)>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in plan.Files)
            {
                Add(item.Path, item.Kind, item.Content);
            }

            Add("gbc-sprites-manifest.json", "manifest", () => JsonSerializer.SerializeToUtf8Bytes(
                new Manifest(1, Path.GetFileName(input), Hash(rom), plan.TitleId, header, plan.Scope,
                    plan.RasterPolicy, plan.AnchorPolicy, plan.TimelinePolicy, selection,
                    plan.SourceContextCount, plan.SourceBoundFrameCount, plan.SelectedRasterCount, ExportByteLimit,
                    plan.Catalog, plan.RawSources, plan.DecodedArt, plan.ComposedPalettes, plan.Rasters, artifacts),
                GbcSpritesJsonContext.Default.Manifest));
            var materialized = new List<(string Path, byte[] Bytes)>();
            long total = 0;
            foreach (var item in planned)
            {
                token.ThrowIfCancellationRequested();
                var bytes = item.Content();
                total += bytes.Length;
                if (total > ExportByteLimit)
                {
                    throw new InvalidDataException("GBC sprite export exceeds 128 MiB");
                }

                if (item.Kind != "manifest")
                {
                    artifacts.Add(new Artifact(item.Relative, item.Kind, bytes.Length, Hash(bytes)));
                }

                materialized.Add((item.Path, bytes));
            }

            foreach (var item in materialized)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in materialized)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcSprites.Completed", plan.Rasters.Count, Markup.Escape(root)));
            return 0;

            void Add(string relative, string kind, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "GBC sprites");
                if (!destinations.Add(path))
                {
                    throw new InvalidDataException("Duplicate GBC sprite output");
                }

                if (Directory.Exists(path))
                {
                    throw new InvalidDataException("GBC sprite destination is a directory");
                }

                for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("GBC sprite destination parent is a file");
                    }
                }

                sources.RejectAliases(path);
                planned.Add((path, relative, kind, content));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static TitlePlan PlanThps2(byte[] rom, Selection selection, CancellationToken token)
    {
        var catalog = GbcThps2SpriteCatalog.Load(rom, token);
        if ((uint)selection.ClothingIndex >= 3)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "THPS2 clothing must be 0..2");
        }

        if (selection.ContextIndex is { } selectedContext && (uint)selectedContext >= catalog.Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "THPS2 context must be 0..51");
        }

        if (selection.FrameIndex is { } selectedFrame
            && (uint)selectedFrame >= catalog.Contexts[selection.ContextIndex!.Value].Frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "Frame ID exceeds the selected source context");
        }

        var files = new List<Planned>();
        var raw = new SortedDictionary<(int Offset, int Bytes), GbcThps2SpriteCatalog.Source>();
        var decodedArt = new List<DecodedArtExport>();
        var palettes = new List<PaletteExport>();
        var rasters = new List<Raster>();
        foreach (var table in catalog.SourceTables)
        {
            Collect(table.Source);
        }

        foreach (var evidence in catalog.Evidence)
        {
            Collect(evidence.Source);
        }

        foreach (var context in catalog.Contexts)
        {
            Collect(context.ArtRootPointer);
        }

        foreach (var table in catalog.ArtTables)
        {
            Collect(table.Source);
            var owner = catalog.Contexts.First(context => context.ArtTable.Address == table.Address);
            foreach (var record in table.Records)
            {
                Collect(record.Descriptor);
                Collect(record.StoredSource);
                if (record.CompressedHeader is { } header)
                {
                    Collect(header);
                }

                var path = $"art/art_{record.Descriptor.RomOffset:x6}.2bpp.bin";
                decodedArt.Add(new DecodedArtExport(record.Descriptor.RomOffset, path, 512, record.DecodedSha256));
                files.Add(new Planned(path, "decodedArtPhysicalRecord",
                    () => catalog.ReadDecodedArt(owner.Index, record.Index)));
            }
        }

        foreach (var table in catalog.TemplateTables)
        {
            Collect(table.RootPointer);
            Collect(table.Source);
            foreach (var reference in table.References)
            {
                Collect(reference.Pointer);
            }
        }

        foreach (var template in catalog.Templates)
        {
            Collect(template.Source);
        }

        foreach (var palette in catalog.Palettes)
        {
            Collect(palette.Skin);
            Collect(palette.Shared);
            Collect(palette.ClothingWord);
            var path = $"palettes/character_{palette.CharacterIndex:D2}/clothing_{palette.ClothingIndex}.rgb555.bin";
            palettes.Add(new PaletteExport(palette.CharacterIndex, palette.ClothingIndex, path, 64, palette.Sha256));
            files.Add(new Planned(path, "composedObjectPalette",
                () => catalog.ReadPalette(palette.CharacterIndex, palette.ClothingIndex)));
        }

        foreach (var word in catalog.UnboundPaletteWords)
        {
            Collect(word.Source);
        }

        foreach (var script in catalog.ScriptRoots)
        {
            Collect(script.Pointer);
        }

        foreach (var command in catalog.ScriptCommands)
        {
            Collect(command.Source);
        }

        foreach (var handler in catalog.CommandHandlers)
        {
            Collect(handler.Pointer);
        }

        var rawSources = raw.Values.Select(source => new SourceExport(source.RomOffset, source.Bytes,
            $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin", source.Sha256)).ToArray();
        foreach (var source in raw.Values)
        {
            var path = $"raw/rom_{source.RomOffset:x6}_{source.Bytes:x4}.bin";
            files.Add(new Planned(path, "sourceRomRegion", () => catalog.ReadSource(source)));
        }

        var selectedCount = 0;
        foreach (var context in catalog.Contexts.Where(context =>
                     selection.ContextIndex is null || context.Index == selection.ContextIndex))
        {
            foreach (var frame in context.Frames.Where(frame =>
                     selection.FrameIndex is null || frame.Index == selection.FrameIndex))
            {
                var path = $"frames/{context.Name}/clothing_{selection.ClothingIndex}/{frame.Name}.png";
                selectedCount++;
                files.Add(new Planned(path, "authoredBodyFrame", () =>
                {
                    var image = catalog.RenderFrame(context.Index, frame.Index, selection.ClothingIndex, token);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.Pixels.Span.CopyTo(rgba);
                    var png = ImageWriter.WritePngToMemory(image.Width, image.Height, rgba);
                    rasters.Add(new Raster(context.Index, frame.Index, selection.ClothingIndex, path, image.Width,
                        image.Height,
                        frame.PixelOriginOffsetX, frame.PixelOriginOffsetY, frame.ObjectAnchorX, frame.ObjectAnchorY,
                        Hash(rgba), Hash(png), frame.Index));
                    return png;
                }));
            }
        }

        var contexts = catalog.Contexts.Select(context => new Thps2Context(context.Index, context.Name,
            context.CharacterIndex, context.ArtMode, context.SpriteKind, context.ArtRootPointer,
            context.ArtTable.Address,
            context.Frames.Select(frame => new Thps2Frame(frame.Index, frame.Name, frame.Template.Address,
                frame.PiecePointer, frame.Art.Descriptor.RomOffset, frame.PixelWidth, frame.PixelHeight,
                frame.MinimumOamOffsetX, frame.MinimumOamOffsetY, frame.PixelOriginOffsetX, frame.PixelOriginOffsetY,
                frame.ObjectAnchorX, frame.ObjectAnchorY)).ToArray())).ToArray();
        var templateTables = catalog.TemplateTables.Select(table => new Thps2TemplateTable(table.Kind,
            table.RootPointer, table.Source, table.References.Select(reference => new Thps2TemplateReference(
                    reference.Index, reference.Pointer, reference.Address, reference.Status,
                    reference.Template?.Address))
                .ToArray())).ToArray();
        var metadata = JsonSerializer.SerializeToElement(new Thps2Metadata(catalog.RomSha256,
                GbcThps2SpriteCatalog.HistoryPolicy, contexts, catalog.ArtTables, templateTables, catalog.Templates,
                catalog.Palettes, catalog.UnboundPaletteWords, catalog.SourceTables, catalog.Evidence,
                catalog.ScriptRoots, catalog.ScriptCommands, catalog.CommandHandlers),
            GbcSpritesThps2JsonContext.Default.Thps2Metadata);
        return new TitlePlan("thps2-gbc",
            "Rendered subset of 5275 source-bound skater frames in 52 contexts; all source owners, raw regions, decoded art records and three clothing palettes remain exported regardless of selection. Other object templates are metadata only; complete gameplay sprites and animation scheduling are outside this export",
            GbcThps2SpriteCatalog.RasterPolicy, GbcThps2SpriteCatalog.AnchorPolicy,
            GbcThps2SpriteCatalog.TimelinePolicy,
            52, 5275, selectedCount, metadata, rawSources, decodedArt, palettes, files, rasters);

        void Collect(GbcThps2SpriteCatalog.Source source)
        {
            if (!raw.TryAdd((source.RomOffset, source.Bytes), source)
                && raw[(source.RomOffset, source.Bytes)] != source)
            {
                throw new InvalidDataException("Conflicting owners for a THPS2 source ROM region");
            }
        }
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

    internal sealed record Selection(int? ContextIndex, int? FrameIndex, int ClothingIndex,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CharacterIndex = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MenuLevelIndex = null);

    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);

    internal sealed record SourceExport(int RomOffset, int Bytes, string Path, string Sha256);

    internal sealed record DecodedArtExport(int DescriptorOffset, string Path, int Bytes, string Sha256);

    internal sealed record PaletteExport(
        int? CharacterIndex,
        int ClothingIndex,
        string Path,
        int Bytes,
        string Sha256,
        int? ContextIndex = null);

    internal sealed record Raster(
        int ContextIndex,
        int FrameIndex,
        int ClothingIndex,
        string Path,
        int Width,
        int Height,
        int PixelOriginOffsetX,
        int PixelOriginOffsetY,
        int ObjectAnchorX,
        int ObjectAnchorY,
        string RgbaSha256,
        string PngSha256,
        int? SourceFrameIndex = null);

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        GbcCartridgeHeader Header,
        string Scope,
        string RasterPolicy,
        string AnchorPolicy,
        string TimelinePolicy,
        Selection Selection,
        int SourceContextCount,
        int SourceBoundFrameCount,
        int SelectedRasterCount,
        int MaximumOutputBytes,
        JsonElement Catalog,
        IReadOnlyList<SourceExport> RawSources,
        IReadOnlyList<DecodedArtExport> DecodedArt,
        IReadOnlyList<PaletteExport> ComposedPalettes,
        IReadOnlyList<Raster> Rasters,
        IReadOnlyList<Artifact> Artifacts);

    // Each title serializes its native source types in a separate context.
    // Common manifests therefore do not collide on nested types named Source.
    internal sealed record Thps2Frame(
        int Index,
        string Name,
        int TemplateAddress,
        GbcThps2SpriteCatalog.Source PiecePointer,
        int ArtDescriptorOffset,
        int PixelWidth,
        int PixelHeight,
        int MinimumOamOffsetX,
        int MinimumOamOffsetY,
        int PixelOriginOffsetX,
        int PixelOriginOffsetY,
        int ObjectAnchorX,
        int ObjectAnchorY);

    internal sealed record Thps2Context(
        int Index,
        string Name,
        int CharacterIndex,
        int ArtMode,
        int SpriteKind,
        GbcThps2SpriteCatalog.Source ArtRootPointer,
        int ArtTableAddress,
        IReadOnlyList<Thps2Frame> Frames);

    internal sealed record Thps2TemplateReference(
        int Index,
        GbcThps2SpriteCatalog.Source Pointer,
        int Address,
        string Status,
        int? TemplateAddress);

    internal sealed record Thps2TemplateTable(
        int Kind,
        GbcThps2SpriteCatalog.Source RootPointer,
        GbcThps2SpriteCatalog.Source Source,
        IReadOnlyList<Thps2TemplateReference> References);

    internal sealed record Thps2Metadata(
        string RomSha256,
        string HistoryPolicy,
        IReadOnlyList<Thps2Context> Contexts,
        IReadOnlyList<GbcThps2SpriteCatalog.ArtTable> ArtTables,
        IReadOnlyList<Thps2TemplateTable> TemplateTables,
        IReadOnlyList<GbcThps2SpriteCatalog.PieceTemplate> Templates,
        IReadOnlyList<GbcThps2SpriteCatalog.PaletteVariant> Palettes,
        IReadOnlyList<GbcThps2SpriteCatalog.UnboundPaletteWord> UnboundPaletteWords,
        IReadOnlyList<GbcThps2SpriteCatalog.SourceTable> SourceTables,
        IReadOnlyList<GbcThps2SpriteCatalog.SourceEvidence> Evidence,
        IReadOnlyList<GbcThps2SpriteCatalog.ScriptRoot> ScriptRoots,
        IReadOnlyList<GbcThps2SpriteCatalog.ScriptCommand> ScriptCommands,
        IReadOnlyList<GbcThps2SpriteCatalog.CommandHandler> CommandHandlers);

    internal sealed record Planned(string Path, string Kind, Func<byte[]> Content);

    internal sealed record TitlePlan(
        string TitleId,
        string Scope,
        string RasterPolicy,
        string AnchorPolicy,
        string TimelinePolicy,
        int SourceContextCount,
        int SourceBoundFrameCount,
        int SelectedRasterCount,
        JsonElement Catalog,
        IReadOnlyList<SourceExport> RawSources,
        IReadOnlyList<DecodedArtExport> DecodedArt,
        IReadOnlyList<PaletteExport> ComposedPalettes,
        IReadOnlyList<Planned> Files,
        List<Raster> Rasters);
}

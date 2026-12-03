using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Media.Images;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports a selected GBC map layer or the full initial maps and their verified source inputs.</summary>
public static class GbcLevelsCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.input.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.output.Help") };
        var level = new Option<int?>("--level")
        {
            Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.level.Help"),
            Arity = ArgumentArity.ExactlyOne
        };
        var tileState = new Option<int?>("--tile-state")
        {
            Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.tileState.Help"),
            Arity = ArgumentArity.ExactlyOne
        };
        var mapCopy = new Option<int?>("--map-copy")
        {
            Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.mapCopy.Help"),
            Arity = ArgumentArity.ExactlyOne
        };
        var collisionDiagnostic = new Option<bool>("--collision-diagnostic")
        {
            Description = CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.collisionDiagnostic.Help")
        };
        var command = new Command("gbc-levels",
            CliHelp.Get("CLI.Help.GbcLevelsCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(level);
        command.Options.Add(tileState);
        command.Options.Add(mapCopy);
        command.Options.Add(collisionDiagnostic);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output),
                result.GetValue(level), result.GetValue(tileState), result.GetValue(mapCopy),
                result.GetValue(collisionDiagnostic), token));
        });
        return command;
    }

    internal static int Execute(string input, string? outputDirectory, CancellationToken token = default)
        => Execute(input, outputDirectory, null, null, null, false, token);

    private static int Execute(string input, string? outputDirectory, int? levelIndex, int? stateIndex,
        int? mapCopyContext, bool collisionDiagnostic, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!levelIndex.HasValue && (stateIndex.HasValue || mapCopyContext.HasValue || collisionDiagnostic))
            {
                throw new ArgumentException(CliHelp.Get("CLI.Mobile.GbcLevels.LevelRequired"));
            }

            if (stateIndex.HasValue && (mapCopyContext.HasValue || collisionDiagnostic))
            {
                throw new ArgumentException(CliHelp.Get("CLI.Mobile.GbcLevels.TileStateSelection"));
            }
            using var source = GbcCartridgeInput.Open(input, token, static length => length is 1048576 or 2097152);
            if (source.Length is not (1048576 or 2097152))
            {
                throw new InvalidDataException("Unsupported GBC cartridge extent");
            }

            var rom = new byte[(int)source.Length];
            source.ReadExactly(rom);
            if (levelIndex is { } selectedIndex && stateIndex is null)
            {
                return WriteSelectedLayer(input, outputDirectory, rom, selectedIndex, mapCopyContext, collisionDiagnostic,
                    token);
            }

            var header = GbcCartridgeHeader.Read(rom);
            if (!levelIndex.HasValue && GbcThps1LevelCatalog.IsSupported(rom))
            {
                return GbcThps12LevelsExport.ExecuteThps1(input, outputDirectory, rom, token);
            }

            if (!levelIndex.HasValue && GbcThps2LevelCatalog.IsSupported(rom))
            {
                return GbcThps12LevelsExport.ExecuteThps2(input, outputDirectory, rom, token);
            }

            var catalog = GbcThps3LevelCatalog.Load(rom, token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-levels"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            if (levelIndex is { } selectedLevel && stateIndex is { } selectedState)
            {
                var name = FormattableString.Invariant($"level_{selectedLevel:D2}_tiles_{selectedState:D2}.png");
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC levels");
                sources.RejectAliases(path);
                var image = catalog.RenderBackgroundTileState(selectedLevel, selectedState, token);
                SourceSafeOutputFile.WriteTransactionally(path, sources, temporary =>
                {
                    using var stream = File.Create(temporary);
                    PngExporter.WriteAsync(image, stream, token).GetAwaiter().GetResult();
                }, token);
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcLevels.TileStateCompleted",
                    selectedLevel, selectedState, Markup.Escape(path)));
                return 0;
            }
            var planned = new List<(string Path, Func<byte[]> Content)>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var artifacts = new List<Artifact>();
            var rasters = new List<Raster>();
            foreach (var level in catalog.Levels)
            {
                var index = level.Index;
                var stem = $"level_{index:D2}";
                Add(stem + "/descriptor.bin", "levelDescriptor", index, null, () => catalog.ReadDescriptor(index));
                Add(stem + "/palette-rgb555.bin", "backgroundPalette", index, null, () => catalog.ReadPalette(index));
                Add(stem + "/visual-dictionary-prefix.bin", "visualDictionaryRequiredPrefix", index, null,
                    () => catalog.ReadVisualDictionary(index));
                Add(stem + "/collision-dictionary-prefix.bin", "collisionDictionaryRequiredPrefix", index, null,
                    () => catalog.ReadCollisionDictionary(index));
                Add(stem + "/setup.bin", "nativeSetupAndConditionalPlacements", index, null,
                    () => catalog.ReadSetup(index));
                Add(stem + "/visual-map-u16le.bin", "logicalVisualMapLittleEndian", index, null,
                    () => LittleEndian(catalog.ReadVisualMap(index)));
                Add(stem + "/collision-map-u8.bin", "logicalCollisionMap", index, null,
                    () => catalog.ReadCollisionMap(index));
                foreach (var slot in level.Streams.Select(stream => stream.Slot))
                {
                    Add($"{stem}/stream_{slot}.stored.bin", "storedStream", index, slot,
                        () => catalog.ReadStoredStream(index, slot));
                    Add($"{stem}/stream_{slot}.decoded.bin", "decodedStreamIncludingPadding", index, slot,
                        () => catalog.ReadDecodedStream(index, slot));
                }

                AddRaster(index, false, stem + "/background.png");
                AddRaster(index, true, stem + "/collision-diagnostic.png");
            }

            Add("shared/collision-masks-2bpp.bin", "nativeCollisionMaskTiles", null, null, catalog.ReadCollisionMasks);
            Add("shared/collision-diagnostic-palette-rgb555.bin", "nativeCollisionDiagnosticPalette", null, null,
                catalog.ReadCollisionDiagnosticPalette);
            Add("gbc-levels-manifest.json", "manifest", null, null, () => JsonSerializer.SerializeToUtf8Bytes(
                new Manifest(1, Path.GetFileName(input), Hash(rom), "thps3-gbc", header,
                    "Nine initial gameplay backgrounds, raw collision dictionaries and conditional placement records; live objects, object scripts, animation, map mutation and collision simulation remain outside this export",
                    GbcThps3LevelCatalog.RasterPolicy, GbcThps3LevelCatalog.CollisionPolicy,
                    GbcThps3LevelCatalog.DictionaryExtentPolicy, catalog.Levels, catalog.CollisionMasks,
                    catalog.CollisionDiagnosticPalette, rasters, artifacts), GbcLevelsJsonContext.Default.Manifest));
            // Preflight every destination before any rendering or publication;
            // materialize the complete bounded batch before writing any output.
            var materialized = new List<(string Path, byte[] Bytes)>();
            long total = 0;
            foreach (var item in planned)
            {
                token.ThrowIfCancellationRequested();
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
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in materialized)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcLevels.Completed", catalog.Levels.Count, Markup.Escape(root)));
            return 0;

            void AddRaster(int index, bool collision, string path)
            {
                var kind = collision ? "nativeCollisionDiagnostic" : "initialBackground";
                Add(path, kind, index, null, () =>
                {
                    token.ThrowIfCancellationRequested();
                    var image = collision
                        ? catalog.RenderCollisionDiagnostic(index, token)
                        : catalog.RenderBackground(index, token);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.Pixels.Span.CopyTo(rgba);
                    var png = ImageWriter.WritePngToMemory(image.Width, image.Height, rgba);
                    rasters.Add(new Raster(index, kind, path, image.Width, image.Height, Hash(rgba), Hash(png)));
                    return png;
                });
            }

            void Add(string relative, string kind, int? index, int? slot, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "GBC levels");
                if (!destinations.Add(path))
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

                sources.RejectAliases(path);
                planned.Add((path, () =>
                {
                    var bytes = content();
                    if (kind != "manifest")
                    {
                        artifacts.Add(new Artifact(relative, kind, index, slot, bytes.Length, Hash(bytes)));
                    }

                    return bytes;
                }
                ));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static int WriteSelectedLayer(string input, string? outputDirectory, byte[] rom, int index,
        int? mapCopyContext, bool collisionDiagnostic, CancellationToken token)
    {
        var levels = GbcLevel2DSource.LoadLevels(rom, token);
        if ((uint)index >= (uint)levels.Count || levels[index].LevelIndex != index)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, CliHelp.Get("CLI.Mobile.GbcLevels.InvalidLevel"));
        }

        var selection = levels[index];
        var stem = FormattableString.Invariant($"level_{index:D2}");
        if (mapCopyContext is { } copy)
        {
            selection = selection.MapCopyStates.SingleOrDefault(state => state.MapCopyContext == copy)
                        ?? throw new ArgumentOutOfRangeException(nameof(mapCopyContext), copy,
                            CliHelp.Get("CLI.Mobile.GbcLevels.MapCopyUnavailable"));
            stem += FormattableString.Invariant($"_copy_{copy:D2}");
        }

        var layer = collisionDiagnostic ? Level2DLayer.CollisionDiagnostic : Level2DLayer.Art;
        if (!selection.Layers.Contains(layer))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Mobile.GbcLevels.CollisionUnavailable"));
        }

        var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-levels"));
        var name = stem + (collisionDiagnostic ? "_collision-diagnostic.png" : ".png");
        var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC levels");
        selection.WritePng(layer, path, GbcLevel2DSource.GetPngProtectedSourcePaths(input, token), token);
        var message = collisionDiagnostic ? "CLI.Mobile.GbcLevels.CollisionCompleted" : "CLI.Mobile.GbcLevels.LevelCompleted";
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, message, index, Markup.Escape(path)));
        return 0;
    }

    private static byte[] LittleEndian(ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2, 2), values[index]);
        }

        return bytes;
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

    internal sealed record Raster(
        int LevelIndex,
        string Kind,
        string Path,
        int Width,
        int Height,
        string RgbaSha256,
        string PngSha256);

    internal sealed record Artifact(
        string Path,
        string Kind,
        int? LevelIndex,
        int? StreamSlot,
        int Bytes,
        string Sha256);

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        GbcCartridgeHeader Header,
        string Scope,
        string RasterPolicy,
        string CollisionPolicy,
        string DictionaryExtentPolicy,
        IReadOnlyList<GbcThps3LevelCatalog.Level> Levels,
        GbcThps3LevelCatalog.Source CollisionMasks,
        GbcThps3LevelCatalog.Source CollisionDiagnosticPalette,
        IReadOnlyList<Raster> Rasters,
        IReadOnlyList<Artifact> Artifacts);
}

using System.CommandLine;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Converts the Vicarious Visions DS carts' models to glTF.
///     A DS geometry file is a packed Nintendo GX display list behind an 84-byte
///     header, and the container names it <c>.\%08x.%08x.geometry.bin</c> from two
///     ids the ARM9 holds. So the command works over the container (a <c>.gob</c>
///     beside its <c>.gfc</c>, or a <c>.nds</c> cart it opens straight through)
///     rather than over a file list — and because those ids also name the model's
///     texture bank, the two halves are bound by spelling rather than by guesswork.
/// </summary>
public static class NdsMeshCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.outputOption.Help")
        };
        var limitOption = new Option<int>("--limit")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.limitOption.Help"),
            DefaultValueFactory = _ => 0
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.verboseOption.Help") };
        var animationsOption = new Option<bool>("--animations")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.animationsOption.Help")
        };
        var levelsOption = new Option<bool>("--levels")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.levelsOption.Help")
        };
        var collisionOverlayOption = new Option<bool>("--collision-overlay")
        {
            Description = CliHelp.Get("CLI.Help.NdsMeshCommand.Create.collisionOverlayOption.Help")
        };

        var command = new Command("nds-mesh", CliHelp.Get("CLI.Help.NdsMeshCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(limitOption);
        command.Options.Add(verboseOption);
        command.Options.Add(animationsOption);
        command.Options.Add(levelsOption);
        command.Options.Add(collisionOverlayOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(limitOption),
                parseResult.GetValue(verboseOption),
                parseResult.GetValue(animationsOption),
                parseResult.GetValue(levelsOption),
                parseResult.GetValue(collisionOverlayOption),
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input, string? outputDir, int limit, bool verbose,
        bool animations = false, bool levels = false,
        bool collisionOverlay = false,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.InputNotFound", Markup.Escape(input)));
            return 1;
        }

        using var container = NdsContainer.Open(input);
        if (container == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.NoGOBContainerFoundPassA"));
            return 1;
        }

        var output = outputDir ?? Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(input)) ?? ".",
            Path.GetFileNameWithoutExtension(input) + "_models");
        Directory.CreateDirectory(output);

        var catalog = NdsTextureLookup.Build(container, cancellationToken);
        var clipSource = animations ? NdsClipSource.Build(container) : null;
        if (levels)
        {
            return ExportLevels(
                container, catalog, output, verbose, collisionOverlay, cancellationToken);
        }

        var naming = NdsModelNaming.For(container);
        var converted = 0;
        var empty = 0;
        var triangles = 0;
        var textured = 0;
        var animated = 0;
        var clipCount = 0;

        foreach (var entry in container.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (limit > 0 && converted >= limit)
            {
                break;
            }

            var model = TryBuild(container, entry, catalog, clipSource, naming);
            if (model == null)
            {
                continue;
            }

            if (model.Animations.Count > 0)
            {
                animated++;
                clipCount += model.Animations.Count;
            }

            if (model.TriangleCount == 0)
            {
                empty++;
                continue;
            }

            var result = ModelExportService.Export(model, new MeshExportRequest
            {
                OutputDirectory = output,
                OutputStem = model.Name,
                CancellationToken = cancellationToken
            });

            converted++;
            triangles += model.TriangleCount;
            if (model.Textures.Count > 0)
            {
                textured++;
            }

            if (verbose)
            {
                Report(model, result.OutputPaths.Count > 0);
            }
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.NdsMesh.ConvertedModelsTrianglesWithResolvedTextures",
            converted,
            triangles,
            textured,
            animated > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.AnimatedClips", animated, clipCount) : "",
            empty > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.WithNoGeometry", empty) : ""));
        return converted > 0 ? 0 : 1;
    }

    /// <summary>
    ///     Composites every multi-piece model set into one document. See
    ///     <see cref="NdsLevelCompositor" /> for why merging is the whole job: the
    ///     pieces are authored in world space and share their set's texture bank.
    ///     <see cref="NdsModelSetBounds" /> then says whether the set is a LEVEL or a
    ///     many-part model, which the container spells identically, and the output is
    ///     named <c>level_</c> or <c>set_</c> accordingly.
    /// </summary>
    private static int ExportLevels(
        IArchiveFileSystem container, NdsTextureLookup catalog, string output,
        bool verbose, bool collisionOverlay, CancellationToken cancellationToken)
    {
        var naming = NdsModelNaming.For(container);
        var exported = 0;
        var worlds = 0;
        var entities = 0;
        var pieces = 0;
        var triangles = 0;
        var authored = 0;

        var sets = NdsLevelComposer.GroupSets(container, cancellationToken);
        foreach (var (idA, members) in sets.OrderByDescending(s => s.Value.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (members.Count < 2)
            {
                continue;
            }

            // The cart NAMES its sets, which settles level-or-model outright; the
            // size measurement is the answer for a bare .gob, which has no code.
            naming.Sets.TryGetValue(idA, out var setName);
            var isLevel = setName != null
                ? NdsSetNames.IsLevel(setName)
                : NdsModelSetBounds.IsWorldScale(ReadGeometry(container, members));
            var fallbackPrefix = isLevel ? "level" : "set";
            var name = setName != null
                ? NdsSetNames.ToStem(NdsSetNames.DisplayName(setName))
                : $"{fallbackPrefix}_{idA:x8}";

            var composed = NdsLevelComposer.Compose(
                container, idA, name, catalog, naming, isLevel, cancellationToken);
            if (composed == null)
            {
                continue;
            }

            if (collisionOverlay && isLevel && setName != null)
            {
                var selectedEntry = members
                    .OrderBy(static member => member.IdB)
                    .First().Entry;
                CollisionOverlayResolver.TryPopulateNdsLevel(
                    composed.Document,
                    container,
                    selectedEntry,
                    idA,
                    naming,
                    cancellationToken);
            }

            var result = ModelExportService.Export(composed.Document, new MeshExportRequest
            {
                OutputDirectory = output,
                OutputStem = name,
                CancellationToken = cancellationToken
            });
            exported++;
            if (isLevel)
            {
                worlds++;
            }

            pieces += composed.Pieces;
            authored += composed.NamedPieces;
            entities += composed.Entities;
            triangles += composed.Document.TriangleCount;
            if (verbose)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.NdsMesh.PiecesTrisDecalsLifted",
                    name,
                    composed.Pieces,
                    composed.Document.TriangleCount,
                    composed.LiftedDecals,
                    composed.Entities > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.EntitiesPlaced", composed.Entities) : "",
                    result.OutputPaths.Count > 0 ? "" : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.ExportFailed")));
            }
        }

        if (entities > 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.PlacedGameplayEntities", entities));
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.NdsMesh.CompositedModelSetsWorldScalePieces",
            exported,
            worlds,
            pieces,
            triangles,
            authored));
        return 0;
    }

    /// <summary>The parsed geometry of a set's pieces, for the size fallback.</summary>
    private static List<NdsGeometryFile> ReadGeometry(
        IArchiveFileSystem container, List<(uint IdB, ArchiveEntry Entry)> members)
    {
        var parsed = new List<NdsGeometryFile>();
        foreach (var (_, entry) in members)
        {
            try
            {
                if (NdsGeometryFile.TryParseValidated(container.ReadEntry(entry), out var geometry))
                {
                    parsed.Add(geometry);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                // Unreadable pieces do not contribute to the verdict.
            }
        }

        return parsed;
    }

    /// <summary>
    ///     The export stem a cart's own names give an entry, or null to keep its
    ///     filename (a bare .gob carries no code, so it has no names).
    /// </summary>
    private static string? StemFor(ArchiveEntry entry, NdsModelNames? naming)
    {
        return naming != null
               && NdsModelSet.TryParseGeometryName(GobNames.TryResolve(entry.Crc), out var idA, out var idB)
            ? naming.StemFor(idA, idB)
            : null;
    }

    internal static ModelDocument BuildDocument(
        string name,
        NdsGeometryFile geometry,
        IReadOnlyList<NdsGeometryGroup> groups,
        NdsTextureSource? textures = null)
    {
        var document = ModelDocument.CreateNative(
            name, ModelSourceKind.Generic, new NdsGeometryNativeSource(geometry, groups));
        NdsGeometryWriter.PopulateNdsGeometry(document, geometry, groups, textures);
        return document;
    }

    /// <summary>Reads one container entry and builds a model, or null if it is not geometry.</summary>
    private static ModelDocument? TryBuild(
        IArchiveFileSystem container, ArchiveEntry entry, NdsTextureLookup catalog,
        NdsClipSource? clipSource = null, NdsModelNames? naming = null)
    {
        byte[] data;
        try
        {
            data = container.ReadEntry(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }

        if (!NdsGeometryFile.TryParseValidated(data, out var geometry))
        {
            return null;
        }

        var groups = NdsGxInterpreter.Run(data, geometry);
        var textures = catalog.For(entry, groups);
        var name = StemFor(entry, naming) ?? Path.GetFileNameWithoutExtension(entry.Name);

        var clips = clipSource?.ClipsFor(entry) ?? [];
        if (clips.Count > 0)
        {
            var document = ModelDocument.CreateNative(
                name, ModelSourceKind.Generic, new NdsGeometryNativeSource(geometry, groups));
            if (NdsAnimatedModelWriter.TryPopulate(document, data, geometry, clips, textures) > 0)
            {
                return document;
            }
        }

        return BuildDocument(name, geometry, groups, textures);
    }

    private static void Report(ModelDocument model, bool exported)
    {
        var source = (NdsGeometryNativeSource)model.NativeSource!;
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.NdsMesh.TrisGroupsJointsTextures",
            Markup.Escape(model.Name),
            model.TriangleCount,
            source.Groups.Count,
            source.File.JointCount,
            model.Textures.Count,
            exported ? "" : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsMesh.ExportFailed")));
    }
}

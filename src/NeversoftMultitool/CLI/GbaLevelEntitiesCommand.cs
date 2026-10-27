using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gba;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Dumps the per-level entity table at level-record <c>+0x150</c> as inspection
///     JSON. See <see cref="GbaLevelEntityTable" />.
/// </summary>
/// <remarks>
///     A separate verb rather than a flag on <c>gba-level</c>: that command iterates
///     the art scanner's DEDUPLICATED level list, and doing this from there would
///     silently drop 19 of the ROM's 510 entity records.
/// </remarks>
public static class GbaLevelEntitiesCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GbaLevelEntitiesCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GbaLevelEntitiesCommand.Create.outputOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.GbaLevelEntitiesCommand.Create.verboseOption.Help")
        };

        var command = new Command(
            "gba-level-entities",
            CliHelp.Get("CLI.Help.GbaLevelEntitiesCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(verboseOption)));
        });
        return command;
    }

    internal static int Execute(string input, string? outputPath, bool verbose)
    {
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.FileNotFound", Markup.Escape(input)));
            return 1;
        }

        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(input);
        }
        catch (IOException ex)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }

        var records = GbaLevelEntityTable.FindLevelRecordOffsets(rom);
        if (records.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaLevelEntities.EmptyInput"));
            return 0;
        }

        var names = GbaLevelCarver.ListLevels(rom);
        var levels = new List<GbaLevelEntityTableSnapshot>();
        var total = 0;

        // The gap table names the negative-type records. It is the engine's own
        // join: the gap constructor masks the type word and searches this table.
        var gapTable = GbaGapTable.Find(rom);
        var gapsById = GbaGapTable.ByIdOf(gapTable);
        var gapCategories = GbaGapTable.CategoriesOf(gapTable);
        var gapEntities = 0;
        var unresolvedGaps = 0;

        for (var i = 0; i < records.Count; i++)
        {
            var entities = GbaLevelEntityTable.TryRead(rom, records[i]);
            if (entities == null)
            {
                continue;
            }

            total += entities.Count;

            // Variants past the art scanner's deduplicated list have no name of
            // their own; say so rather than borrowing the base level's.
            var name = i < names.Count ? names[i].Name : null;
            levels.Add(new GbaLevelEntityTableSnapshot(
                i,
                records[i],
                name,
                GbaLevelEntityTable.TableOffset(rom, records[i]),
                entities.Count,
                [
                    .. entities.Select(e =>
                    {
                        if (!e.IsGap)
                        {
                            return new GbaLevelEntitySnapshot(
                                e.WorldX, e.WorldY, e.CellX, e.CellY,
                                e.Field2, e.Field3, e.Field4, e.Field5, e.Field6, e.Field7,
                                e.Type, false, null, null, null, null);
                        }

                        gapEntities++;
                        var known = gapsById.TryGetValue(e.GapId, out var gap);
                        if (!known) { unresolvedGaps++; } return new GbaLevelEntitySnapshot(
                            e.WorldX, e.WorldY, e.CellX, e.CellY,
                            e.Field2, e.Field3, e.Field4, e.Field5, e.Field6, e.Field7,
                            e.Type, true, e.GapId,
                            known ? gap.Name : null,
                            known ? gap.Score : null,
                            gapCategories.GetValueOrDefault(e.GapId));
                    })
                ]));

            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  record {i,2} @ 0x{records[i]:X6}  {entities.Count,3} entities  "
                    + $"{Markup.Escape(name ?? "(variant)")}");
            }
        }

        var manifest = new GbaLevelEntityManifest(
            1,
            Path.GetFileName(input),
            rom.Length,
            GbaLevelEntityTable.TableField,
            GbaLevelEntityTable.RecordBytes,
            GbaLevelEntityTable.RawUnitsPerCell,
            records.Count,
            total,
            // Partly decoded now, and only where the engine's own code says so:
            // worldX/worldY are established, the last word is the type the walk at
            // 0x08014304 dispatches on, and a negative type is a trick gap whose id
            // resolves in the cartridge's gap table. Fields 2-5 remain unread, and
            // no field is a height — the engine computes an entity's Z from its X
            // and Y through the collision query at 0x08023168.
            "partiallyDecoded",
            "notApplied",
            levels,
            gapTable.Count > 0 ? gapTable[0].Offset : -1,
            gapsById.Count,
            gapTable.Count(g => g.IsCategory),
            gapEntities,
            unresolvedGaps,
            [
                .. gapTable.Where(g => !g.IsCategory).Select(g => new GbaGapSnapshot(
                    g.Id, g.Name, g.Score, gapCategories.GetValueOrDefault(g.Id), g.Flags))
            ]);

        var json = JsonSerializer.Serialize(manifest, GbaLevelEntityJsonContext.Default.GbaLevelEntityManifest);
        var target = outputPath ?? Path.Combine(
            "TestOutput", Path.GetFileNameWithoutExtension(input) + "-entities.json");
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(target, json);

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaLevelEntities.Completed", records.Count, total, Markup.Escape(target)));
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaLevelEntities.Guidance"));
        return 0;
    }
}

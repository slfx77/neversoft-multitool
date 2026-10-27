using System.CommandLine;
using NeversoftMultitool.Core.QbKey;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class QbKeyImportCommand
{
    public static Command CreateCommand()
    {
        var strings = CliHelp.Catalog;
        var namesFileArg = new Argument<string>("names-file")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyImportCommand.CreateCommand.namesFileArg.Help")
        };
        var psxDirOption = new Option<string?>("--psx-dir")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyImportCommand.CreateCommand.psxDirOption.Help")
        };
        var exportOption = new Option<string?>("-e", "--export")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyImportCommand.CreateCommand.exportOption.Help")
        };

        var importCmd = new Command("import",
            CliHelp.Get("CLI.Help.QbKeyImportCommand.CreateCommand.importCmd.Help"));
        importCmd.Arguments.Add(namesFileArg);
        importCmd.Options.Add(psxDirOption);
        importCmd.Options.Add(exportOption);

        importCmd.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var presentation = CliHelp.Use(strings);

            var namesFile = parseResult.GetValue(namesFileArg)!;
            var psxDir = parseResult.GetValue(psxDirOption);
            var export = parseResult.GetValue(exportOption);

            return Task.FromResult(ExecuteImport(namesFile, psxDir, export));
        });

        return importCmd;
    }

    private static int ExecuteImport(string namesFile, string? psxDir, string? export)
    {
        using var presentation = CliHelp.Use(CliHelp.Catalog);
        if (!File.Exists(namesFile))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.MissingNames",
                Markup.Escape(namesFile)));
            return 1;
        }

        // Read candidate names
        var names = File.ReadAllLines(namesFile)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.Loaded",
            names.Count, Markup.Escape(Path.GetFileName(namesFile))));

        // Hash all names and check against existing dictionary
        var newMappings = new Dictionary<uint, string>();
        var knownCount = 0;
        foreach (var name in names)
        {
            var hash = QbKey.Hash(name);
            if (QbKey.TryResolve(hash) != null)
            {
                knownCount++;
            }
            else
            {
                newMappings.TryAdd(hash, name);
            }
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.KnownSummary",
            knownCount, newMappings.Count));

        // Check against PSX hashes if directory provided
        if (!string.IsNullOrEmpty(psxDir))
        {
            if (!Directory.Exists(psxDir))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.MissingPsxDirectory",
                    Markup.Escape(psxDir)));
                return 1;
            }

            DisplayPsxMatches(names, psxDir);
        }

        // Export merged dictionary
        if (!string.IsNullOrEmpty(export))
        {
            var allMappings = new Dictionary<string, uint>();
            foreach (var name in names)
            {
                allMappings.TryAdd(name, QbKey.Hash(name));
            }

            QbKeyCrossRefCommand.ExportMappings(export, allMappings, null);
        }

        return 0;
    }

    private static void DisplayPsxMatches(HashSet<string> names, string psxDir)
    {
        var (textureHashes, meshHashes) = QbKeyCrossRef.CollectAllPsxHashes(psxDir);

        var textureMatches = new List<(string Name, uint Hash)>();
        var meshMatches = new List<(string Name, uint Hash)>();

        foreach (var name in names)
        {
            var hash = QbKey.Hash(name);
            if (textureHashes.Contains(hash))
            {
                textureMatches.Add((name, hash));
            }

            if (meshHashes.Contains(hash))
            {
                meshMatches.Add((name, hash));
            }
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.TextureSummary",
            textureMatches.Count, textureHashes.Count));
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyImport.MeshSummary",
            meshMatches.Count, meshHashes.Count));

        DisplayImportMatchTable("Texture", textureMatches);
        DisplayImportMatchTable("Mesh", meshMatches);
    }

    private static void DisplayImportMatchTable(string pool, List<(string Name, uint Hash)> matches)
    {
        if (matches.Count == 0)
        {
            return;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]{pool} Matches ({matches.Count}):[/]");

        var table = new Table();
        table.AddColumn("Name");
        table.AddColumn("Hash");
        table.AddColumn("Status");

        foreach (var (name, hash) in matches.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var known = QbKey.TryResolve(hash);
            var status = known != null ? "[dim]known[/]" : "[green]NEW[/]";
            table.AddRow(Markup.Escape(name), $"0x{hash:X8}", status);
        }

        AnsiConsole.Write(table);
    }
}

using System.CommandLine;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.QbKey;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class QbKeyCrossRefCommand
{
    public static Command CreateCommand()
    {
        var strings = CliHelp.Catalog;
        var ddmDirArg = new Argument<string>("ddm-dir")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.ddmDirArg.Help")
        };
        var psxDirArg = new Argument<string>("psx-dir")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.psxDirArg.Help")
        };
        var exportOption = new Option<string?>("-e", "--export")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.exportOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.verboseOption.Help")
        };
        var unmatchedOption = new Option<bool>("--show-unmatched")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.unmatchedOption.Help")
        };
        var scanArchivesOption = new Option<string?>("--scan-archives")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.scanArchivesOption.Help")
        };
        var scanPshOption = new Option<string?>("--scan-psh")
        {
            Description = CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.scanPshOption.Help")
        };

        var crossRefCmd = new Command("cross-ref",
            CliHelp.Get("CLI.Help.QbKeyCrossRefCommand.CreateCommand.crossRefCmd.Help"));
        crossRefCmd.Arguments.Add(ddmDirArg);
        crossRefCmd.Arguments.Add(psxDirArg);
        crossRefCmd.Options.Add(exportOption);
        crossRefCmd.Options.Add(verboseOption);
        crossRefCmd.Options.Add(unmatchedOption);
        crossRefCmd.Options.Add(scanArchivesOption);
        crossRefCmd.Options.Add(scanPshOption);

        crossRefCmd.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var presentation = CliHelp.Use(strings);
            var ddmDir = parseResult.GetValue(ddmDirArg)!;
            var psxDir = parseResult.GetValue(psxDirArg)!;
            var export = parseResult.GetValue(exportOption);
            var verbose = parseResult.GetValue(verboseOption);
            var showUnmatched = parseResult.GetValue(unmatchedOption);
            var scanArchives = parseResult.GetValue(scanArchivesOption);
            var scanPsh = parseResult.GetValue(scanPshOption);

            return Task.FromResult(Execute(ddmDir, psxDir, export, verbose, showUnmatched,
                scanArchives, scanPsh, cancellationToken));
        });

        return crossRefCmd;
    }

    internal static int Execute(string ddmDir, string psxDir, string? export,
        bool verbose, bool showUnmatched, string? scanArchives, string? scanPsh,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);

        if (!Directory.Exists(ddmDir))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.MissingDdmDirectory",
                Markup.Escape(ddmDir)));
            return 1;
        }

        if (!Directory.Exists(psxDir))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.MissingPsxDirectory",
                Markup.Escape(psxDir)));
            return 1;
        }

        var stopwatch = Stopwatch.StartNew();
        var result = QbKeyCrossRef.Run(ddmDir, psxDir);
        stopwatch.Stop();

        DisplaySummaryHeader(result);
        if (verbose)
        {
            DisplayPerFileDetails(result);
        }

        if (result.AllDiscoveredMappings.Count > 0)
        {
            DisplayDiscoveredMappings(result);
        }

        if (showUnmatched)
        {
            DisplayUnmatched(result);
        }

        DisplayCrossRefTotals(result, stopwatch.Elapsed);

        // Archive scan
        ArchiveScanResult? archiveScan = null;
        if (!string.IsNullOrEmpty(scanArchives))
        {
            if (!Directory.Exists(scanArchives))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.MissingBuildsDirectory",
                    Markup.Escape(scanArchives)));
                return 1;
            }

            archiveScan = RunArchiveScan(scanArchives, psxDir);
        }

        // PSH scan
        PshScanResult? pshScan = null;
        if (!string.IsNullOrEmpty(scanPsh))
        {
            if (!Directory.Exists(scanPsh))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.MissingPshBuildsDirectory",
                    Markup.Escape(scanPsh)));
                return 1;
            }

            pshScan = RunPshScan(scanPsh, psxDir);
        }

        // Export (includes archive + PSH scan matches if available)
        if (!string.IsNullOrEmpty(export))
        {
            ExportMappings(export, result.AllDiscoveredMappings,
                archiveScan?.AllMatches, pshScan?.Matches);
        }

        return 0;
    }

    private static void DisplaySummaryHeader(CrossRefResult result)
    {
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.InputSummary",
                result.TotalDdmFiles,
                result.TotalPsxFiles,
                result.MatchedFilePairs));
        AnsiConsole.WriteLine();
    }

    private static void DisplayPerFileDetails(CrossRefResult result)
    {
        var fileTable = new Table();
        fileTable.AddColumn("DDM File");
        fileTable.AddColumn("PSX File");
        fileTable.AddColumn(new TableColumn("Matches").RightAligned());
        fileTable.AddColumn(new TableColumn("DDM Names").RightAligned());
        fileTable.AddColumn(new TableColumn("PSX Hashes").RightAligned());
        fileTable.AddColumn(new TableColumn("Rate").RightAligned());

        foreach (var fr in result.FileResults)
        {
            var rate = fr.PsxHashCount > 0
                ? $"{(double)fr.Matches.Count / fr.PsxHashCount:P0}"
                : "-";
            var matchColor = fr.Matches.Count > 0 ? "green" : "dim";
            fileTable.AddRow(
                fr.DdmFile,
                fr.PsxFile,
                $"[{matchColor}]{fr.Matches.Count}[/]",
                fr.DdmNameCount.ToString(),
                fr.PsxHashCount.ToString(),
                rate);
        }

        AnsiConsole.Write(fileTable);
        AnsiConsole.WriteLine();
    }

    private static void DisplayDiscoveredMappings(CrossRefResult result)
    {
        AnsiConsole.MarkupLine($"[bold]Discovered Mappings ({result.AllDiscoveredMappings.Count} unique, " +
                               $"{result.NewDiscoveries} new):[/]");

        var mappingTable = new Table();
        mappingTable.AddColumn("Name");
        mappingTable.AddColumn("Hash");
        mappingTable.AddColumn("Status");

        foreach (var (name, hash) in result.AllDiscoveredMappings.OrderBy(kv => kv.Key))
        {
            var existing = QbKey.TryResolve(hash);
            var status = existing != null ? "[dim]known[/]" : "[green]NEW[/]";
            mappingTable.AddRow(name, $"0x{hash:X8}", status);
        }

        AnsiConsole.Write(mappingTable);
        AnsiConsole.WriteLine();
    }

    private static void DisplayUnmatched(CrossRefResult result)
    {
        var allUnmatchedNames = result.FileResults
            .SelectMany(fr => fr.UnmatchedDdmNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (allUnmatchedNames.Count > 0)
        {
            AnsiConsole.MarkupLine($"[bold]Unmatched DDM Names ({allUnmatchedNames.Count}):[/]");
            var nameTable = new Table();
            nameTable.AddColumn("Name");
            nameTable.AddColumn("QBKey Hash");

            foreach (var name in allUnmatchedNames)
            {
                nameTable.AddRow(name, $"0x{QbKey.Hash(name):X8}");
            }

            AnsiConsole.Write(nameTable);
            AnsiConsole.WriteLine();
        }

        var allUnmatchedHashes = result.FileResults
            .SelectMany(fr => fr.UnmatchedPsxHashes)
            .Distinct()
            .OrderBy(h => h)
            .ToList();

        if (allUnmatchedHashes.Count > 0)
        {
            AnsiConsole.MarkupLine($"[bold]Unmatched PSX Hashes ({allUnmatchedHashes.Count}):[/]");
            var hashTable = new Table();
            hashTable.AddColumn("Hash");
            hashTable.AddColumn("Known Name");

            foreach (var hash in allUnmatchedHashes)
            {
                var known = QbKey.TryResolve(hash) ?? "-";
                hashTable.AddRow($"0x{hash:X8}", known);
            }

            AnsiConsole.Write(hashTable);
            AnsiConsole.WriteLine();
        }
    }

    private static void DisplayCrossRefTotals(CrossRefResult result, TimeSpan elapsed)
    {
        var meshPct = result.TotalMeshHashes > 0
            ? $" ({(double)result.TotalMeshMatches / result.TotalMeshHashes:P1})"
            : "";
        var texPct = result.TotalTextureHashes > 0
            ? $" ({(double)result.TotalTextureMatches / result.TotalTextureHashes:P1})"
            : "";
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.Complete",
                result.TotalMatches,
                result.AllDiscoveredMappings.Count,
                result.NewDiscoveries,
                elapsed.TotalSeconds));
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.MeshSummary",
                result.TotalMeshMatches,
                result.TotalMeshHashes,
                meshPct));
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.TextureSummary",
                result.TotalTextureMatches,
                result.TotalTextureHashes,
                texPct));
    }

    private static ArchiveScanResult RunArchiveScan(string buildsPath, string psxDir)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ArchiveHeading"));

        var stopwatch = Stopwatch.StartNew();
        var scan = QbKeyCrossRef.ScanArchiveNames(buildsPath, psxDir);
        stopwatch.Stop();

        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ArchiveComplete",
                scan.ArchivesScanned,
                scan.ArchiveErrors,
                scan.TotalCandidateNames,
                stopwatch.Elapsed.TotalSeconds));

        var texPct = scan.TotalTextureHashes > 0
            ? $" ({(double)scan.TextureMatches.Count / scan.TotalTextureHashes:P1})"
            : "";
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ArchiveTextureSummary",
                scan.TextureMatches.Count, scan.TotalTextureHashes, texPct));
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ArchiveMeshSummary",
                scan.MeshMatches.Count, scan.TotalMeshHashes));
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ArchiveNewSummary",
                scan.NewDiscoveries));

        DisplayArchiveMatchTable("Texture", scan.TextureMatches);
        DisplayArchiveMatchTable("Mesh", scan.MeshMatches);

        return scan;
    }

    private static PshScanResult RunPshScan(string buildsPath, string psxDir)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.PshHeading"));

        var stopwatch = Stopwatch.StartNew();
        var scan = PshScanner.ScanPshNames(buildsPath, psxDir);
        stopwatch.Stop();

        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.PshComplete",
                scan.TotalPshFiles,
                scan.TotalCandidateNames,
                stopwatch.Elapsed.TotalSeconds));

        var meshPct = scan.TotalMeshHashes > 0
            ? $" ({(double)scan.Matches.Count / scan.TotalMeshHashes:P1})"
            : "";
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.PshMeshSummary",
                scan.Matches.Count, scan.TotalMeshHashes, meshPct));
        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.PshNewSummary",
                scan.NewDiscoveries));

        if (scan.Matches.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[bold]PSH Mesh Matches ({scan.Matches.Count}):[/]");

            var matchTable = new Table();
            matchTable.AddColumn("Name");
            matchTable.AddColumn("Hash");
            matchTable.AddColumn("Status");

            foreach (var m in scan.Matches.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                var known = QbKey.TryResolve(m.Hash);
                var status = known != null ? "[dim]known[/]" : "[green]NEW[/]";
                matchTable.AddRow(m.Name, $"0x{m.Hash:X8}", status);
            }

            AnsiConsole.Write(matchTable);
        }

        return scan;
    }

    private static void DisplayArchiveMatchTable(string pool, List<QbKeyMapping> matches)
    {
        if (matches.Count == 0)
        {
            return;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]Archive {pool} Matches ({matches.Count}):[/]");

        var matchTable = new Table();
        matchTable.AddColumn("Name");
        matchTable.AddColumn("Hash");
        matchTable.AddColumn("Status");

        foreach (var m in matches.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var known = QbKey.TryResolve(m.Hash);
            var status = known != null ? "[dim]known[/]" : "[green]NEW[/]";
            matchTable.AddRow(m.Name, $"0x{m.Hash:X8}", status);
        }

        AnsiConsole.Write(matchTable);
    }

    internal static void ExportMappings(string path, Dictionary<string, uint> crossRefMappings,
        List<QbKeyMapping>? archiveMatches, List<QbKeyMapping>? pshMatches = null)
    {
        using var presentation = CliHelp.Use(CliHelp.Catalog);
        // Merge all sources with existing known names
        var merged = new Dictionary<uint, string>(QbKey.GetAllKnownMappings());
        foreach (var (name, hash) in crossRefMappings)
        {
            merged.TryAdd(hash, name);
        }

        if (archiveMatches != null)
        {
            foreach (var m in archiveMatches)
            {
                merged.TryAdd(m.Hash, m.Name.ToLowerInvariant());
            }
        }

        if (pshMatches != null)
        {
            foreach (var m in pshMatches)
            {
                merged.TryAdd(m.Hash, m.Name);
            }
        }

        var sorted = merged.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).ToList();
        var sb = new StringBuilder();

        foreach (var (hash, name) in sorted)
        {
            sb.AppendLine($"{name}=0x{hash:X8}");
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, sb.ToString());
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.QbKeyCrossRef.ExportComplete",
            sorted.Count, Markup.Escape(path)));
    }
}

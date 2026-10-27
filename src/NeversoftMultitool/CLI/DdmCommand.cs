using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class DdmCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput/DDM"
        };
        var texturesOption = new Option<string>("-t", "--textures")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.texturesOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.verboseOption.Help")
        };
        var ddxOption = new Option<string>("-d", "--ddx")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.ddxOption.Help")
        };
        var allOption = new Option<bool>("--all")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.allOption.Help")
        };
        var psxOption = new Option<string>("-p", "--psx")
        {
            Description = CliHelp.Get("CLI.Help.DdmCommand.Create.psxOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("ddm", CliHelp.Get("CLI.Help.DdmCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(texturesOption);
        command.Options.Add(verboseOption);
        command.Options.Add(ddxOption);
        command.Options.Add(allOption);
        command.Options.Add(psxOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var textures = parseResult.GetValue(texturesOption);
            var verbose = parseResult.GetValue(verboseOption);
            var ddx = parseResult.GetValue(ddxOption);
            var all = parseResult.GetValue(allOption);
            var psx = parseResult.GetValue(psxOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelper = parseResult.GetValue(blenderHelperOption);

            if (all)
            {
                return Task.FromResult(ExecuteAll(
                    input, output, textures, verbose, ddx, psx, format, blenderHelper, cancellationToken));
            }

            return Task.FromResult(Execute(input, output, textures, verbose, ddx, psx, format, blenderHelper,
                cancellationToken));
        });

        return command;
    }

    internal static int ExecuteAll(
        string parentDir,
        string output,
        string? textures,
        bool verbose,
        string? ddxPath,
        string? psxPath,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(parentDir))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.ErrorDirectoryNotFound", Markup.Escape(parentDir)));
            return 1;
        }

        var levelDirs = Directory.GetDirectories(parentDir)
            .Where(d => Directory.GetFiles(d, "*.ddm",
                new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Length > 0)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        cancellationToken.ThrowIfCancellationRequested();

        if (levelDirs.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.NoSubdirectoriesWithDdmFilesFound"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.FoundLevelDirectories", levelDirs.Count));

        var stopwatch = Stopwatch.StartNew();
        var totalConverted = 0;
        var totalErrors = 0;

        foreach (var dir in levelDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            var levelOutput = Path.Combine(output, name);
            var exitCode = Execute(
                dir,
                levelOutput,
                textures,
                verbose,
                ddxPath,
                psxPath,
                format,
                blenderHelperPath,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (exitCode == 0)
            {
                totalConverted++;
            }
            else
            {
                totalErrors++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        stopwatch.Stop();
        var errorInfo = totalErrors > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.Errors", totalErrors) : "";
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ddm.BatchCompleteLevelsInS",
            totalConverted,
            levelDirs.Count,
            errorInfo,
            stopwatch.Elapsed.TotalSeconds));

        cancellationToken.ThrowIfCancellationRequested();
        return totalErrors > 0 ? 1 : 0;
    }

    internal static int Execute(string input, string output, string? textures, bool verbose,
        string? ddxPath, string? psxPath, MeshOutputFormat format,
        string? blenderHelperPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.ErrorDirectoryNotFound", Markup.Escape(input)));
            return 1;
        }

        var allDdmFiles = Directory.GetFiles(input, "*.ddm",
            new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
        cancellationToken.ThrowIfCancellationRequested();

        if (allDdmFiles.Length == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.NoDdmFilesFoundInThe"));
            return 0;
        }

        var duplicateOutputStems = FindDuplicateOutputStems(
            allDdmFiles.Where(static file =>
                !Path.GetFileNameWithoutExtension(file)
                    .EndsWith("_o", StringComparison.OrdinalIgnoreCase)));
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateOutputStems.Length > 0)
        {
            foreach (var stem in duplicateOutputStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.ErrorMultipleDDMInputsMapTo", Markup.Escape(stem)));
            }

            return 1;
        }

        ddxPath = ResolveCompanionDir(input, ddxPath, "*.ddx", "DDX");
        psxPath = ResolveCompanionDir(input, psxPath, "*.psx", "PSX");
        cancellationToken.ThrowIfCancellationRequested();

        var (placedLevels, objectDdmStems) = ClassifyDdmFiles(
            allDdmFiles, psxPath, cancellationToken);
        var standaloneDdmFiles = allDdmFiles
            .Where(f => !placedLevels.ContainsKey(f) &&
                        !objectDdmStems.Contains(Path.GetFileNameWithoutExtension(f)))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(output);
        cancellationToken.ThrowIfCancellationRequested();

        var textureInfo = textures != null && Directory.Exists(textures)
            ? $", textures={Markup.Escape(textures)}"
            : "";
        var ddxInfo = ddxPath != null ? $", ddx={Markup.Escape(ddxPath)}" : "";
        var placedInfo = placedLevels.Count > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.PlacedLevelS", placedLevels.Count) : "";
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ddm.FoundDDMFileS",
            allDdmFiles.Length,
            placedInfo,
            textureInfo,
            ddxInfo));

        return ExecuteCoreExport(
            standaloneDdmFiles,
            placedLevels,
            output,
            verbose,
            textures,
            ddxPath,
            psxPath,
            format,
            blenderHelperPath,
            cancellationToken);
    }

    /// <summary>Exports placed and standalone DDM inputs with their original companion policies and reports confirmed outputs retained after partial failure or cancellation.</summary>
    /// <param name="standaloneDdmFiles">Unplaced primary inputs in the original processing order.</param>
    /// <param name="placedLevels">Primary inputs and their selected PSX layout companions.</param>
    /// <param name="output">Destination directory for this level or input batch.</param>
    /// <param name="verbose">Whether to report original complete results and errors per input.</param>
    /// <param name="texturePath">Optional independent texture directory.</param>
    /// <param name="ddxPath">Optional DDX texture companion directory.</param>
    /// <param name="psxDir">Optional explicit PSX layout file or directory.</param>
    /// <param name="format">Selected output writers.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="cancellationToken">Original processing token, including checks after writer return.</param>
    /// <returns>Zero when every input completes, or one when any input fails.</returns>
    /// <remarks>Failed inputs retain confirmed writer outputs without contributing converted-file or triangle counts.</remarks>
    /// <exception cref="OperationCanceledException">The original cancellation failure propagates after reporting the current input's confirmed outputs.</exception>
    private static int ExecuteCoreExport(
        string[] standaloneDdmFiles,
        Dictionary<string, string> placedLevels,
        string output,
        bool verbose,
        string? texturePath,
        string? ddxPath,
        string? psxDir,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var converted = 0;
        var failed = 0;
        var totalTriangles = 0;

        foreach (var (ddmFile, levelPsx) in placedLevels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(ddmFile);
            var publishedPaths = new List<string>();
            try
            {
                var result = MeshExportCliOptions.ExportFile(
                    ddmFile,
                    output,
                    ModelSourceKind.Ddm,
                    format,
                    blenderHelperPath,
                    cancellationToken,
                    name,
                    hasPlacedPsxCompanion: true,
                    ddxPath: ddxPath,
                    psxPath: psxDir ?? levelPsx,
                    ddmTexturePath: texturePath,
                    onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));
                cancellationToken.ThrowIfCancellationRequested();
                EnsureOutputWritten(result);
                totalTriangles += result.Triangles;
                converted++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Ddm.Triangles",
                        Markup.Escape(name),
                        result.Triangles));
                }
            }
            catch (OperationCanceledException)
            {
                MeshExportCliOptions.ReportRetainedOutputs(ddmFile, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                MeshExportCliOptions.ReportRetainedOutputs(ddmFile, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Ddm.Error",
                        Markup.Escape(name),
                        ex.Message.EscapeMarkup()));
                }
                MeshExportCliOptions.ReportRetainedOutputs(ddmFile, output, publishedPaths);
            }
        }

        foreach (var file in standaloneDdmFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(file);
            var publishedPaths = new List<string>();
            try
            {
                var result = MeshExportCliOptions.ExportFile(
                    file,
                    output,
                    ModelSourceKind.Ddm,
                    format,
                    blenderHelperPath,
                    cancellationToken,
                    name,
                    ddxPath: ddxPath,
                    ddmTexturePath: texturePath,
                    onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));
                cancellationToken.ThrowIfCancellationRequested();
                EnsureOutputWritten(result);
                totalTriangles += result.Triangles;
                converted++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Ddm.Triangles",
                        Markup.Escape(name),
                        result.Triangles));
                }
            }
            catch (OperationCanceledException)
            {
                MeshExportCliOptions.ReportRetainedOutputs(file, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
            {
                MeshExportCliOptions.ReportRetainedOutputs(file, output, publishedPaths);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Ddm.Error",
                        Markup.Escape(name),
                        ex.Message.EscapeMarkup()));
                }
                MeshExportCliOptions.ReportRetainedOutputs(file, output, publishedPaths);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var total = standaloneDdmFiles.Length + placedLevels.Count;
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ddm.ConvertedFilesTriangles",
            converted,
            total,
            totalTriangles,
            failed > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ddm.Failed", failed) : ""));
        cancellationToken.ThrowIfCancellationRequested();
        return failed > 0 ? 1 : 0;
    }

    private static void EnsureOutputWritten(MeshExportResult result)
    {
        if (result.OutputPaths.Count == 0)
        {
            throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ddm.DDMContainedNoExportableGeometry"));
        }
    }

    /// <summary>
    ///     Auto-detects a companion directory: checks input dir for matching files, then sibling dir.
    /// </summary>
    private static string? ResolveCompanionDir(string input, string? explicitPath,
        string searchPattern, string siblingName)
    {
        if (!string.IsNullOrEmpty(explicitPath))
        {
            return explicitPath;
        }

        var files = Directory.GetFiles(input, searchPattern,
            new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
        return files.Length > 0 ? input : ResolveSiblingDirectory(input, siblingName);
    }

    /// <summary>
    ///     Classifies DDM files into placed levels (have PSX companion) and object companions (_o suffix).
    /// </summary>
    private static (Dictionary<string, string> PlacedLevels, HashSet<string> ObjectStems)
        ClassifyDdmFiles(
            string[] allDdmFiles,
            string? psxPath,
            CancellationToken cancellationToken)
    {
        var placedLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var objectStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(psxPath))
        {
            return (placedLevels, objectStems);
        }

        foreach (var ddmFile in allDdmFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stem = Path.GetFileNameWithoutExtension(ddmFile);
            if (stem.EndsWith("_o", StringComparison.OrdinalIgnoreCase))
            {
                objectStems.Add(stem);
                continue;
            }

            var psx = FindCompanionFile(psxPath, stem, ".psx");
            if (psx != null)
            {
                placedLevels[ddmFile] = psx;
            }
        }

        return (placedLevels, objectStems);
    }

    private static string? ResolveSiblingDirectory(string inputDir, string siblingName)
    {
        var parent = Path.GetDirectoryName(inputDir);
        if (string.IsNullOrEmpty(parent))
        {
            return null;
        }

        var sibling = Path.Combine(parent, siblingName);
        return Directory.Exists(sibling) ? sibling : null;
    }

    private static string? FindCompanionFile(string directory, string stem, string extension)
    {
        if (File.Exists(directory))
        {
            return Path.GetExtension(directory).Equals(extension, StringComparison.OrdinalIgnoreCase)
                ? directory
                : null;
        }

        if (!Directory.Exists(directory))
        {
            return null;
        }

        var files = Directory.GetFiles(directory, stem + extension,
            new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
        return files.Length > 0 ? files[0] : null;
    }

    internal static string[] FindDuplicateOutputStems(IEnumerable<string> paths)
    {
        return paths
            .GroupBy(
                static path => Path.GetFileNameWithoutExtension(path),
                StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static stem => stem, StringComparer.Ordinal)
            .ToArray();
    }
}

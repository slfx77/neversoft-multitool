using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.SceneTex;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class Ps2TexCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.Ps2TexCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.Ps2TexCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.Ps2TexCommand.Create.verboseOption.Help")
        };
        var gifQwordOrderOption = new Option<string>("--gif-qword-order")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2TexCommand.Create.gifQwordOrderOption.Help"),
            DefaultValueFactory = _ => "0123"
        };

        var command = new Command("ps2tex", CliHelp.Get("CLI.Help.Ps2TexCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(gifQwordOrderOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            var gifQwordOrderText = parseResult.GetValue(gifQwordOrderOption)!;

            return Task.FromResult(Execute(
                input,
                output,
                verbose,
                gifQwordOrderText,
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        string gifQwordOrderText,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Ps2GifQwordWordOrder.TryParse(gifQwordOrderText, out var gifQwordWordOrder))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ps2Tex.ErrorInvalidGIFQwordOrderExpected",
                Markup.Escape(gifQwordOrderText)));
            return 1;
        }

        List<string> files;

        if (File.Exists(input))
        {
            files = [input];
        }
        else if (Directory.Exists(input))
        {
            files = Directory.GetFiles(input, "*.*", SearchOption.AllDirectories)
                .Where(IsPs2TextureFile)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.ErrorPathNotFound", Markup.Escape(input)));
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.NoTEXIMGFilesFound"));
            return 0;
        }

        // Probe for unsupported files
        var (supported, unsupported) = FormatProbe.PartitionFiles(files, FormatProbe.ProbeTexture);
        if (unsupported.Count > 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ps2Tex.FoundFilesSupportedUnsupported",
                files.Count,
                supported.Count,
                unsupported.Count));
            foreach (var (fileName, reason) in unsupported)
            {
                AnsiConsole.MarkupLine($"  [yellow]\u26a0[/] {Markup.Escape(fileName)}: {Markup.Escape(reason)}");
            }

            files = supported;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.NoSupportedTEXIMGFilesTo"));
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);

        // Separate zone TEX files from standard TEX/IMG files.
        // Zone TEX files must be processed together (merged VRAM map) because
        // textures can reference pixel data from one file and CLUT data from another.
        var standardFiles = new List<string>();
        var zoneTexFiles = new List<string>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var data = File.ReadAllBytes(file);
                if (ThawZoneTexFile.IsThawZoneTex(data))
                {
                    zoneTexFiles.Add(file);
                }
                else
                {
                    standardFiles.Add(file);
                }
            }
            catch
            {
                standardFiles.Add(file);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var failed = 0;
        var totalTextures = 0;

        // Process zone TEX files as a batch with merged VRAM map
        if (zoneTexFiles.Count > 0)
        {
            var zoneResult = ProcessZoneTexFiles(
                zoneTexFiles,
                output,
                verbose,
                gifQwordWordOrder,
                cancellationToken);
            totalTextures += zoneResult.Textures;
            if (zoneResult.Textures > 0)
            {
                converted += zoneResult.FilesConverted;
            }

            failed += zoneResult.FilesFailed;
        }

        // Process standard TEX/IMG files individually. Only colliding stems mirror
        // their source folders; unique and direct-file inputs retain the flat layout.
        var standardPlan = MeshOutputPathPlanner.Plan(
            standardFiles,
            GetStandardStem,
            Directory.Exists(input) ? input : null);
        if (standardPlan.Count > 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.ProcessingStandardTEXIMGFileS", standardPlan.Count));
        }

        foreach (var (file, subdirectory, stem) in standardPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filename = Path.GetFileName(file);

            var result = Ps2TexFile.Parse(file);
            if (!result.Success)
            {
                result = ThawSceneTexFile.Parse(file);
            }

            if (!result.Success)
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(filename)}: " +
                        $"[red]{Markup.Escape(result.ErrorMessage ?? CliHelp.Format(CliHelp.Catalog,
                            "CLI.Console.Ps2Tex.UnknownError"))}[/]");
                }

                continue;
            }

            var fileOutput = subdirectory.Length == 0
                ? output
                : Path.Combine(output, subdirectory);
            var count = Ps2TexFile.SaveAllAsPng(result, fileOutput, stem);
            totalTextures += count;
            converted++;

            if (verbose)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.Ps2Tex.TexturesPNGs",
                    Markup.Escape(filename),
                    result.Textures.Count,
                    count));
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ps2Tex.ConvertedFilesTexturesFailedInS",
            converted,
            files.Count,
            totalTextures,
            failed,
            stopwatch.Elapsed.TotalSeconds));

        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    ///     Process all zone TEX files: decode textures from record metadata using
    ///     upload-snapshot VRAM replay.
    /// </summary>
    private static ZoneTexBatchResult ProcessZoneTexFiles(
        List<string> zoneTexFiles,
        string output,
        bool verbose,
        Ps2GifQwordWordOrder gifQwordWordOrder,
        CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.ProcessingTHAWZoneTEXFileS", zoneTexFiles.Count));

        var textureMap = new Dictionary<uint, Ps2Texture>();

        // Decode all textures from each zone TEX file using prepared source slots, with
        // upload-snapshot fallback when a slot-backed entry cannot be resolved.
        foreach (var file in zoneTexFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = File.ReadAllBytes(file);
            var textures = ThawZoneTexFile.DecodeAllFromFile(data, gifQwordWordOrder);

            foreach (var texture in textures)
            {
                textureMap.TryAdd(texture.Checksum, texture);
            }

            if (verbose)
            {
                var entries = ThawZoneTexFile.ParseHeaderEntries(data);
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.Ps2Tex.RecordsTexturesDecoded",
                    Markup.Escape(Path.GetFileName(file)),
                    entries.Count,
                    textures.Count));
            }
        }

        if (textureMap.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.NoTexturesDecodedFromZoneTEX"));
            return new ZoneTexBatchResult(0, 0, zoneTexFiles.Count);
        }

        // Save as PNGs under "zone_tex" subdirectory
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Ps2TexResult(textureMap.Values.ToList());
        var count = Ps2TexFile.SaveAllAsPng(result, output, "zone_tex");

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Tex.ZoneTEXTexturesDecodedFromPrepared", count));

        return new ZoneTexBatchResult(count, zoneTexFiles.Count, 0);
    }

    /// <summary>
    ///     Detects PS2-family texture files by extension (.tex, .img) or compound
    ///     extension (.tex.ps2, .img.ps2, and PSP .tex.psp/.img.psp — PSP TEX
    ///     dictionaries are the PS2 v5 format verbatim and Remix/P8 PSP IMG
    ///     routes through the content-discriminated PspImgFile).
    /// </summary>
    private static bool IsPs2TextureFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".tex.ps2", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".img.ps2", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".tex.psp", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".img.psp", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetStandardStem(string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        if (stem.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith(".img", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^4];
        }

        return stem;
    }

    private record struct ZoneTexBatchResult(int Textures, int FilesConverted, int FilesFailed);
}

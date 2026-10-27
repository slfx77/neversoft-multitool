using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Font;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Converts PS1-era Neversoft <c>.fnt</c> bitmap fonts to a packed PNG glyph atlas plus a
///     schema-v1 metrics manifest.
/// </summary>
/// <remarks>
///     <c>.fnt</c> is a generic extension and the corpus proves it: THAW and THPS3-PS2 ship
///     unrelated formats under it. Files that fail the strict structural gate are therefore
///     reported as skipped rather than counted as conversion errors.
/// </remarks>
public static class FntCommand
{
    /// <summary>Widest sheet the packer will allocate; the widest corpus glyph is 40 pixels.</summary>
    private const int MaxAtlasWidth = 16384;

    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.FntCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.FntCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var charMapOption = new Option<int?>("--charmap")
        {
            Description =
                CliHelp.Get("CLI.Help.FntCommand.Create.charMapOption.Help")
        };
        var atlasWidthOption = new Option<int>("--atlas-width")
        {
            Description = CliHelp.Get("CLI.Help.FntCommand.Create.atlasWidthOption.Help"),
            DefaultValueFactory = _ => FntAtlasBuilder.DefaultMaxWidth
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.FntCommand.Create.verboseOption.Help")
        };

        var command = new Command(
            "fnt",
            CliHelp.Get("CLI.Help.FntCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(charMapOption);
        command.Options.Add(atlasWidthOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                parseResult.GetValue(charMapOption),
                parseResult.GetValue(atlasWidthOption),
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        int? charMap,
        int atlasWidth,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryValidateArguments(input, charMap, atlasWidth, out var characterMapMode))
        {
            return 1;
        }

        var files = FindFiles(input);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.NoFntFilesFound"));
            return 0;
        }

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var skipped = 0;
        var errors = 0;
        var totalGlyphs = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (ConvertOne(input, file, output, characterMapMode, atlasWidth, verbose, out var glyphs))
            {
                case ConversionOutcome.Converted:
                    converted++;
                    totalGlyphs += glyphs;
                    break;
                case ConversionOutcome.NotThisFormat:
                    skipped++;
                    break;
                default:
                    errors++;
                    break;
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Fnt.ConvertedBitmapFontsGlyphsInS",
            converted,
            files.Length,
            totalGlyphs,
            stopwatch.Elapsed.TotalSeconds,
            skipped == 0 ? string.Empty : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.NotThisFormat", skipped),
            errors == 0 ? string.Empty : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.Errors", errors)));
        return errors == 0 ? 0 : 1;
    }

    private static bool TryValidateArguments(
        string input,
        int? charMap,
        int atlasWidth,
        out FntCharacterMap.Mode? characterMapMode)
    {
        characterMapMode = null;

        if (!File.Exists(input) && !Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.InputDoesNotExist", Markup.Escape(input)));
            return false;
        }

        if (charMap is not (null or 0 or 1 or 2))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.UnsupportedCharmapValueExpected01", charMap));
            return false;
        }

        // Bounded rather than merely positive: the sheet allocates width * height * 4 bytes, so
        // an absurd width would fail as an out-of-memory surprise instead of a clear message.
        if (atlasWidth is <= 0 or > MaxAtlasWidth)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Fnt.AtlasWidthMustBeBetween1", MaxAtlasWidth, atlasWidth));
            return false;
        }

        characterMapMode = charMap is { } mode ? (FntCharacterMap.Mode)mode : null;
        return true;
    }

    private static ConversionOutcome ConvertOne(
        string inputRoot,
        string file,
        string outputRoot,
        FntCharacterMap.Mode? characterMapMode,
        int atlasWidth,
        bool verbose,
        out int glyphCount)
    {
        glyphCount = 0;
        try
        {
            if (!FntFile.TryParse(File.ReadAllBytes(file), out var font))
            {
                // Skips are expected in bulk — 60 of the 443 corpus .fnt files are other
                // formats — so the summary carries the count and only -v names them.
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Fnt.NotANeversoftBitmapFont",
                        Markup.Escape(Path.GetFileName(file))));
                }

                return ConversionOutcome.NotThisFormat;
            }

            var (directory, stem) = GetOutputTarget(inputRoot, file, outputRoot);
            var written = FntOutput.Write(directory, stem, file, font, characterMapMode, atlasWidth);
            glyphCount = font.Glyphs.Length;

            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  [green]{Markup.Escape(Path.GetFileName(file))}[/]: " +
                    $"layout={font.Layout} glyphs={font.Glyphs.Length} " +
                    $"palette={font.Palette.Length} -> {Markup.Escape(Path.GetFileName(written[0]))}");
            }

            return ConversionOutcome.Converted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine(
                $"  [red]{Markup.Escape(Path.GetFileName(file))}: {Markup.Escape(ex.Message)}[/]");
            return ConversionOutcome.Failed;
        }
    }

    private static string[] FindFiles(string input)
    {
        if (File.Exists(input))
        {
            return [input];
        }

        if (!Directory.Exists(input))
        {
            return [];
        }

        return Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories)
            .Where(static file => Path.GetExtension(file)
                .Equals(".fnt", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    ///     Resolves the output directory and shared stem for one font, mirroring the input's
    ///     relative directory so the many same-named fonts across builds cannot overwrite
    ///     each other.
    /// </summary>
    internal static (string Directory, string Stem) GetOutputTarget(
        string inputRoot,
        string filePath,
        string outputRoot)
    {
        string relativePath;
        if (Directory.Exists(inputRoot))
        {
            relativePath = Path.GetRelativePath(
                Path.GetFullPath(inputRoot),
                Path.GetFullPath(filePath));
            if (Path.IsPathRooted(relativePath)
                || relativePath.Equals("..", StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(CliHelp.Format(CliHelp.Catalog,
                    "CLI.Console.Fnt.BitmapFontInputIsOutsideInput",
                    filePath,
                    inputRoot));
            }
        }
        else
        {
            relativePath = Path.GetFileName(filePath);
        }

        var relativeDirectory = Path.GetDirectoryName(relativePath);
        var stem = Path.GetFileNameWithoutExtension(relativePath);
        var directory = string.IsNullOrEmpty(relativeDirectory)
            ? outputRoot
            : Path.Combine(outputRoot, relativeDirectory);

        var outputRelative = Path.GetRelativePath(
            Path.GetFullPath(outputRoot),
            Path.GetFullPath(Path.Combine(directory, stem)));
        if (Path.IsPathRooted(outputRelative)
            || outputRelative.Equals("..", StringComparison.Ordinal)
            || outputRelative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || outputRelative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.Fnt.BitmapFontOutputEscapesOutputRoot",
                directory,
                outputRoot));
        }

        return (directory, stem);
    }

    /// <summary>Outcome of converting one candidate file.</summary>
    private enum ConversionOutcome
    {
        Converted,

        /// <summary>Structurally not a Neversoft bitmap font — counted, but not an error.</summary>
        NotThisFormat,

        Failed
    }
}

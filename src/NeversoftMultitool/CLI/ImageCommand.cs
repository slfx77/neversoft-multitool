using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports standard images and original THPS4 handset sprites from supported sources.</summary>
public static class ImageCommand
{
    /// <summary>Creates the image command with a presentation catalog retained for its later invocation.</summary>
    /// <returns>The command with its existing arguments, defaults and export policy.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ImageCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.ImageCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verbose = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.ImageCommand.Create.verbose.Help") };
        var command = new Command("image",
            CliHelp.Get("CLI.Help.ImageCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(verbose);
        command.SetAction((result, token) => Task.FromResult(ExecuteCore(
            result.GetValue(input)!, result.GetValue(output)!, result.GetValue(verbose), catalog, token)));
        return command;
    }

    /// <summary>Runs the existing image export with the current application catalog.</summary>
    /// <param name="input">The original file, directory or archive.</param>
    /// <param name="output">The existing output directory policy.</param>
    /// <param name="verbose">Whether to report each successfully exported image.</param>
    /// <param name="token">The original discovery and conversion cancellation token.</param>
    /// <returns>Zero for successful conversion; one for an empty batch or any reported failure.</returns>
    /// <exception cref="OperationCanceledException">The original cancellation boundary is reached.</exception>
    internal static int Execute(string input, string output, bool verbose, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return ExecuteCore(input, output, verbose, CliHelp.Catalog, token);
    }

    /// <summary>Retains one presentation catalog while preserving the existing discovery and export behavior.</summary>
    /// <param name="input">The original file, directory or archive.</param>
    /// <param name="output">The existing output directory policy.</param>
    /// <param name="verbose">Whether to report each successfully exported image.</param>
    /// <param name="catalog">The catalog captured for this invocation.</param>
    /// <param name="token">The original discovery and conversion cancellation token.</param>
    /// <returns>The unchanged success, empty and failure exit codes.</returns>
    /// <exception cref="OperationCanceledException">The original cancellation boundary is reached.</exception>
    private static int ExecuteCore(string input, string output, bool verbose, IStringCatalog catalog,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var written = 0;
        var failures = 0;
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SourceSafeOutputFile.PreparedSources? folderSources = null;
        try
        {
            if (Directory.Exists(input))
            {
                var root = Path.GetFullPath(input);
                var outputRoot = Path.GetFullPath(output);
                var comparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(StandardImageFile.IsCandidateFileName)
                    .Where(path => outputRoot.Equals(root, comparison) ||
                                   !path.StartsWith(outputRoot + Path.DirectorySeparatorChar, comparison))
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                folderSources = SourceSafeOutputFile.PrepareSources(files, token);
                foreach (var file in files)
                {
                    Export(() => File.OpenRead(file), Path.GetRelativePath(root, file), []);
                }
            }
            else if (File.Exists(input) && StandardImageFile.IsCandidateFileName(input))
            {
                Export(() => File.OpenRead(input), Path.GetFileName(input), [input]);
            }
            else if (File.Exists(input))
            {
                using var archive = ArchiveFileSystem.TryOpen(input);
                if (archive == null)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Image.UnsupportedInput"));
                }

                Visit(archive, Path.GetFileName(input));
            }
            else
            {
                throw new FileNotFoundException(catalog.GetString("CLI.Image.InputNotFound"), input);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            WriteMessage(catalog, "CLI.Image.ExportFailed", Markup.Escape(ex.Message));
            return 1;
        }

        WriteMessage(catalog, "CLI.Image.Summary", written, failures);
        return written == 0 || failures != 0 ? 1 : 0;

        void Visit(IArchiveFileSystem archive, string prefix)
        {
            var handset = archive.Type == ArchiveAssetType.Jar ? ArchiveAssetBackend.TryBorrowLegacy(archive) : null;
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var relativePath = prefix + "::" + entry.FullName;
                if (StandardImageFile.IsCandidateFileName(entry.Name))
                {
                    Export(() => archive.OpenRead(entry, token), relativePath, [input]);
                }
                else if (handset is not null && Thps4J2MeSpriteFile.IsSpriteTable(entry.Name))
                {
                    ExportHandsetSprites(new ArchiveAssetSource(handset, entry), relativePath);
                }
                else
                {
                    using var nested = archive.TryOpenNested(entry, token);
                    if (nested != null)
                    {
                        Visit(nested, relativePath);
                    }
                }
            }
        }

        void ExportHandsetSprites(ArchiveAssetSource source, string relativePath)
        {
            IReadOnlyList<Thps4J2MeSprite> sprites;
            try
            {
                sprites = Thps4J2MeTextureSet.Read(source, token);
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                ReportInvalid(relativePath, error.Message);
                return;
            }

            if (sprites.Count == 0)
            {
                return;
            }

            var directory = StandardImagePaths.GetBankDirectory(output, relativePath, createSubdirectories: true);
            foreach (var sprite in sprites)
            {
                token.ThrowIfCancellationRequested();
                var name = Thps4J2MeTextureSet.GetSpriteFileName(sprite.Index);
                WriteImage(Path.Combine(directory, name), relativePath + "::" + name, sprite.Width, sprite.Height,
                    sprite.Pixels, [input]);
            }
        }

        void Export(Func<Stream> open, string relativePath, IReadOnlyList<string> sources)
        {
            token.ThrowIfCancellationRequested();
            Ps2TexResult parsed;
            using (var inputStream = open())
            {
                parsed = StandardImageFile.ParseInput(inputStream, token);
            }
            if (!parsed.Success)
            {
                ReportInvalid(relativePath, parsed.ErrorMessage ?? catalog.GetString("CLI.Image.DecodeFailed"));
                return;
            }

            var image = parsed.Textures[0];
            WriteImage(StandardImagePaths.GetOutputPath(output, relativePath), relativePath, image.Width, image.Height,
                image.Pixels!, sources);
        }

        void ReportInvalid(string relativePath, string error)
        {
            failures++;
            WriteMessage(catalog, "CLI.Image.InvalidImage", Markup.Escape(relativePath), Markup.Escape(error));
        }

        void WriteImage(string destination, string relativePath, int width, int height, byte[] pixels,
            IReadOnlyList<string> sources)
        {
            if (!destinations.Add(destination))
            {
                throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                    catalog.GetString("CLI.Image.OutputCollision"), relativePath));
            }

            if (folderSources != null)
            {
                SourceSafeOutputFile.WriteTransactionally(destination, folderSources,
                    path => ImageWriter.WritePng(path, width, height, pixels), token);
            }
            else
            {
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    path => ImageWriter.WritePng(path, width, height, pixels), token);
            }

            written++;
            if (verbose)
            {
                WriteMessage(catalog, "CLI.Image.ConvertedImage", Markup.Escape(relativePath), width, height);
            }
        }
    }

    /// <summary>Writes localized captions while preserving numeric culture and escaped original values.</summary>
    /// <param name="catalog">The catalog captured for this invocation.</param>
    /// <param name="key">The composite-format resource key.</param>
    /// <param name="arguments">Original values, with any untrusted markup already escaped.</param>
    private static void WriteMessage(IStringCatalog catalog, string key, params object?[] arguments)
    {
        var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);
        AnsiConsole.MarkupLine(catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text);
    }
}

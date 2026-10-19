using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports standard images from files, folders, or nested game archives.</summary>
public static class ImageCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "PNG/BMP/static GIF file, folder, or game archive" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory; preserves source folders and nested archive names",
            DefaultValueFactory = _ => "TestOutput"
        };
        var verbose = new Option<bool>("-v", "--verbose") { Description = "Show each exported image" };
        var command = new Command("image",
            "Decode PNG/BMP/static GIF images and export them as PNG, including images inside JAR resource bundles");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(verbose);
        command.SetAction((result, token) => Task.FromResult(Execute(
            result.GetValue(input)!, result.GetValue(output)!, result.GetValue(verbose), token)));
        return command;
    }

    internal static int Execute(string input, string output, bool verbose, CancellationToken token = default)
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
                    throw new InvalidDataException("Input is not a readable image or supported archive.");
                }

                Visit(archive, Path.GetFileName(input));
            }
            else
            {
                throw new FileNotFoundException("Input file or directory was not found.", input);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Image export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        AnsiConsole.MarkupLine($"Exported [green]{written}[/] image(s); [yellow]{failures}[/] failed.");
        return written == 0 || failures != 0 ? 1 : 0;

        void Visit(IArchiveFileSystem archive, string prefix)
        {
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var relativePath = prefix + "::" + entry.FullName;
                if (StandardImageFile.IsCandidateFileName(entry.Name))
                {
                    Export(() => archive.OpenRead(entry, token), relativePath, [input]);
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
                failures++;
                AnsiConsole.MarkupLine(
                    $"[yellow]Invalid image:[/] {Markup.Escape(relativePath)}: {Markup.Escape(parsed.ErrorMessage ?? "decode failed")}");
                return;
            }

            var destination = StandardImagePaths.GetOutputPath(output, relativePath);
            if (!destinations.Add(destination))
            {
                throw new InvalidDataException($"Images map to the same output: {relativePath}");
            }

            var image = parsed.Textures[0];
            if (folderSources != null)
            {
                SourceSafeOutputFile.WriteTransactionally(destination, folderSources,
                    path => ImageWriter.WritePng(path, image.Width, image.Height, image.Pixels!), token);
            }
            else
            {
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    path => ImageWriter.WritePng(path, image.Width, image.Height, image.Pixels!), token);
            }

            written++;
            if (verbose)
            {
                AnsiConsole.MarkupLine($"[green]OK[/] {Markup.Escape(relativePath)} ({image.Width}x{image.Height})");
            }
        }
    }
}

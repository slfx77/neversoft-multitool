using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class InfospaceImageCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.InfospaceImageCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.InfospaceImageCommand.Create.output.Help"), DefaultValueFactory = _ => "TestOutput" };
        var command = new Command("j2me-images", CliHelp.Get("CLI.Help.InfospaceImageCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token));
        });
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        var banks = 0;
        var images = 0;
        var otherResources = 0;
        try
        {
            if (!File.Exists(input))
            {
                throw new FileNotFoundException("Input was not found.", input);
            }

            var sources = SourceSafeOutputFile.PrepareSources([input], token);
            using var archive = ArchiveFileSystem.TryOpen(input);
            if (archive != null)
            {
                Visit(archive, Path.GetFileName(input));
            }
            else
            {
                Export(File.ReadAllBytes(input), Path.GetFileName(input), false);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.InfospaceImage.Completed", images, banks, otherResources));
            return banks == 0 ? 1 : 0;

            void Visit(IArchiveFileSystem current, string prefix)
            {
                foreach (var entry in current.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var relative = prefix + "::" + entry.FullName;
                    if (current.Type == ArchiveAssetType.J2meResource &&
                        InfospaceImageBank.IsCandidateFileName(entry.Name))
                    {
                        Export(current.ReadEntry(entry), relative, true);
                    }
                    else
                    {
                        using var nested = current.TryOpenNested(entry, token);
                        if (nested != null)
                        {
                            Visit(nested, relative);
                        }
                    }
                }
            }

            void Export(byte[] data, string relative, bool allowOtherResources)
            {
                IReadOnlyList<InfospaceImageBank.ImageRecord> records;
                try
                {
                    records = InfospaceImageBank.Read(data);
                }
                catch (InvalidDataException) when (allowOtherResources)
                {
                    otherResources++;
                    return;
                }

                var directory = InfospaceImageBank.GetOutputDirectory(output, relative);
                for (var index = 0; index < records.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var record = records[index];
                    var destination = Path.Combine(directory, record.FileName(index));
                    SourceSafeOutputFile.WriteTransactionally(destination, sources,
                        temporary => ImageWriter.WritePng(temporary, record.Width, record.Height, record.Pixels),
                        token);
                }

                var manifest = InfospaceImageBank.CreateManifest(relative, data, records);
                SourceSafeOutputFile.WriteTransactionally(Path.Combine(directory, "images.json"), sources,
                    temporary => File.WriteAllText(temporary, manifest), token);
                banks++;
                images += records.Count;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.InfospaceImage.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}

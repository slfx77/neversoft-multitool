using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PsxMeshDumpCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.PsxMeshDumpCommand.Create.inputArgument.Help")
        };
        var jsonOption = new Option<string>("--json")
        {
            Description = CliHelp.Get("CLI.Help.PsxMeshDumpCommand.Create.jsonOption.Help"),
            Required = true
        };

        var command = new Command("psx-mesh-dump", CliHelp.Get("CLI.Help.PsxMeshDumpCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(jsonOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var presentation = CliHelp.Use(strings);
            var input = parseResult.GetValue(inputArgument)!;
            var jsonPath = parseResult.GetValue(jsonOption)!;
            return Task.FromResult(Execute(input, jsonPath, cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string jsonPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);

        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.PsxMeshDump.MissingInput",
                Markup.Escape(input)));
            return 1;
        }

        try
        {
            var snapshot = PsxMeshDumpSnapshotBuilder.Build(input);
            cancellationToken.ThrowIfCancellationRequested();
            var json = PsxMeshDumpSnapshotBuilder.Serialize(snapshot);
            cancellationToken.ThrowIfCancellationRequested();
            RejectCanonicalSourcePath(input, jsonPath);

            var directory = Path.GetDirectoryName(jsonPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(jsonPath, json);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.PsxMeshDump.Complete",
                snapshot.Meshes.Count, Markup.Escape(jsonPath)));
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.PsxMeshDump.Error",
                Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static void RejectCanonicalSourcePath(string input, string outputPath)
    {
        // This guards normalized path aliases. Symlink/hard-link identity is a
        // separate filesystem-level overwrite policy.
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(
                Path.GetFullPath(outputPath),
                Path.GetFullPath(input),
                comparison))
        {
            throw new InvalidDataException(
                "output path resolves to the same canonical path as the input PSX source");
        }
    }
}

using System.CommandLine;
using NeversoftMultitool.Core.QbKey;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Project 8's PS3 port ships every DATA file as <c>&lt;QbKey(lowercased filename)&gt;.CHK</c> in
///     the real directory tree. This renames them in place to their re-hash-proven names
///     (<see cref="P8Ps3ChkNames" />). CorpusTool runs it as that build's post-expand step, before
///     the in-place unpack.
/// </summary>
public static class ChkRenameCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.ChkRenameCommand.Create.inputArgument.Help")
        };

        var command = new Command("chk-rename",
            CliHelp.Get("CLI.Help.ChkRenameCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(parseResult.GetValue(inputArgument)!, cancellationToken));
        });

        return command;
    }

    internal static int Execute(string input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.ChkRename.ErrorDirectoryNotFound", Markup.Escape(input)));
            return 1;
        }

        try
        {
            var (renamed, kept) = P8Ps3ChkNames.RenameChkFiles(input, cancellationToken);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.ChkRename.RenamedCHKFileS",
                renamed,
                kept > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.ChkRename.KeptTheirHashNames", kept) : ""));
            return 0;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.ChkRename.Cancelled"));
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.ChkRename.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}

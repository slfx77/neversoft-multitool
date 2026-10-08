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
        var inputArgument = new Argument<string>("input")
        {
            Description = "Root directory to scan for hash-named *.CHK files"
        };

        var command = new Command("chk-rename",
            "Rename Project 8 PS3's hash-named *.CHK files in-place to their proven names");
        command.Arguments.Add(inputArgument);

        command.SetAction((parseResult, cancellationToken) =>
            Task.FromResult(Execute(parseResult.GetValue(inputArgument)!, cancellationToken)));

        return command;
    }

    internal static int Execute(string input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        try
        {
            var (renamed, kept) = P8Ps3ChkNames.RenameChkFiles(input, cancellationToken);
            AnsiConsole.MarkupLine(
                $"Renamed [green]{renamed}[/] .CHK file(s)" +
                (kept > 0 ? $" ([grey]{kept}[/] kept their hash names)" : ""));
            return 0;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}

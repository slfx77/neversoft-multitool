using System.Globalization;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Captures one synchronous CLI action while restoring the original static console owner.</summary>
internal static class CliConsoleCapture
{
    /// <summary>Captures invariant unformatted output with sufficient width for complete status paths.</summary>
    /// <param name="action">The actual synchronous command under the nonparallel console test collection.</param>
    /// <returns>The emitted text after the previous console has been restored.</returns>
    /// <remarks>The action's original exceptions propagate after restoration; asynchronous work must finish outside this scope.</remarks>
    internal static string Run(Action action)
    {
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(captured), Ansi = AnsiSupport.No, Interactive = InteractionSupport.No
        });
        console.Profile.Width = 4096;
        var previous = AnsiConsole.Console;
        try
        {
            AnsiConsole.Console = console;
            action();
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
        return captured.ToString();
    }
}

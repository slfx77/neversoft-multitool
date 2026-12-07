// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.CommandLine;

namespace NeversoftMultitool.CLI;

/// <summary>Times the native model view in one self-closing window and writes a JSON line per file and phase.</summary>
/// <remarks>
///     The window hosts the same shared native view and NMT preparation as the Models tab. It never shows a dialog
///     or waits for input, and closes itself after the last row, on the first failure, or at the plan's deadline.
/// </remarks>
internal static class ViewerTimingCommand
{
    /// <summary>The verb that selects this command.</summary>
    internal const string CommandName = "viewer-timing";

    /// <summary>Creates the command with its help resolved from the current catalog.</summary>
    /// <returns>The command, whose action returns the run's exit code.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var files = new Argument<string[]>("files")
        {
            Arity = ArgumentArity.OneOrMore,
            Description = CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.files.Help")
        };
        var json = new Option<string>("--json")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.json.Help")
        };
        var seconds = new Option<double>("--seconds")
        {
            DefaultValueFactory = _ => 10,
            Description = CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.seconds.Help")
        };
        var width = new Option<int>("--width")
        {
            DefaultValueFactory = _ => 1280,
            Description = CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.width.Help")
        };
        var height = new Option<int>("--height")
        {
            DefaultValueFactory = _ => 720,
            Description = CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.height.Help")
        };
        var command = new Command(CommandName, CliHelp.Get("CLI.Help.ViewerTimingCommand.Create.command.Help"));
        command.Arguments.Add(files);
        command.Options.Add(json);
        command.Options.Add(seconds);
        command.Options.Add(width);
        command.Options.Add(height);
        // Synchronous on purpose: the window's dispatcher must run on this STA main thread.
        command.SetAction(parsed =>
        {
            using var localization = CliHelp.Use(catalog);
            var error = parsed.InvocationConfiguration.Error;
            ViewerTimingPlan plan;
            try
            {
                plan = ViewerTimingPlan.Create(parsed.GetValue(files) ?? [], parsed.GetValue(json) ?? string.Empty,
                    parsed.GetValue(seconds), parsed.GetValue(width), parsed.GetValue(height));
            }
            catch (ArgumentException ex)
            {
                error.WriteLine(ex.Message);
                return 2;
            }

            var startup = new ViewerTimingStartup(plan);
            var started = Start(startup);
            var exitCode = started != 0 ? started : startup.ExitCode;
            if (startup.Failure is { } failure)
            {
                error.WriteLine(CliHelp.Format(catalog, "CLI.Console.ViewerTiming.Failed", failure));
            }

            parsed.InvocationConfiguration.Output.WriteLine(CliHelp.Format(catalog,
                "CLI.Console.ViewerTiming.Completed", startup.WrittenRows, plan.ExpectedRows, plan.JsonPath));
            return exitCode;
        });
        return command;
    }

    /// <summary>Runs the window on this thread when it is the STA main thread, otherwise on a new STA thread.</summary>
    /// <param name="startup">The request the application reads when it launches.</param>
    /// <returns>Zero when the application started and exited, otherwise the entry point's failure code.</returns>
    private static int Start(ViewerTimingStartup startup)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return GuiEntryPoint.RunViewerTiming(startup);
        }

        var started = 1;
        var thread = new Thread(() => started = GuiEntryPoint.RunViewerTiming(startup)) { Name = CommandName };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return started;
    }
}
#endif

// SPDX-License-Identifier: 0BSD

using System.CommandLine;

namespace NeversoftMultitool.CLI;

/// <summary>Writes the records the Data screen decodes from a game folder or archive, without the app.</summary>
public static class RecordsCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var source = new Argument<string>("source") { Description = CliHelp.Get("CLI.Records.Source") };
        var json = new Option<bool>("--json") { Description = CliHelp.Get("CLI.Records.Json") };
        var command = new Command("records", CliHelp.Get("CLI.Records.Description"));
        command.Arguments.Add(source);
        command.Options.Add(json);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return await RecordsListing.WriteAsync(parsed.GetValue(source)!, parsed.GetValue(json), catalog,
                parsed.InvocationConfiguration.Output, parsed.InvocationConfiguration.Error, token).ConfigureAwait(false);
        });
        return command;
    }
}

// SPDX-License-Identifier: 0BSD

using System.CommandLine;

namespace NeversoftMultitool.CLI;

/// <summary>Reads a PlayStation 2 save, or one of the ready-made parks on a disc.</summary>
public static class SaveGameCommand
{
    /// <summary>The command's name, which also keeps the program's banner out of its output.</summary>
    internal const string CommandName = "savegame";

    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var file = new Argument<string>("file") { Description = CliHelp.Get("CLI.SaveGame.File") };
        var game = new Option<string?>("--game") { Description = CliHelp.Get("CLI.SaveGame.Game") };
        var json = new Option<bool>("--json") { Description = CliHelp.Get("CLI.SaveGame.Json") };
        var picture = new Option<string?>("--graphic") { Description = CliHelp.Get("CLI.SaveGame.Graphic") };
        var definitions = new Option<bool>("--definitions") { Description = CliHelp.Get("CLI.SaveGame.Definitions") };
        var command = new Command(CommandName, CliHelp.Get("CLI.SaveGame.Description")) { file, game, json, definitions, picture };
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var request = new SaveGameListing.Request(parsed.GetValue(file)!, parsed.GetValue(game), parsed.GetValue(json),
                parsed.GetValue(definitions), parsed.GetValue(picture));
            return Task.FromResult(SaveGameListing.Write(request, catalog, parsed.InvocationConfiguration.Output,
                parsed.InvocationConfiguration.Error, token));
        });
        return command;
    }
}

using System.CommandLine;

namespace NeversoftMultitool.CLI;

public static class QbKeyCommand
{
    public static Command Create()
    {
        var command = new Command("qbkey", CliHelp.Get("CLI.Help.QbKeyCommand.Create.command.Help"));
        command.Subcommands.Add(QbKeyCrossRefCommand.CreateCommand());
        command.Subcommands.Add(QbKeyImportCommand.CreateCommand());
        return command;
    }
}

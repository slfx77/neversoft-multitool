// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

/// <summary>Writes the source listing for one or all original THPS1 object programs.</summary>
internal static class GbcThps1ProgramsCommand
{
    internal const string CommandName = "gbc-programs";

    internal static Command Create()
    {
        var input = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GbcThps1ProgramsCommand.Input")
        };
        var program = new Option<int?>("--program")
        {
            Description = CliHelp.Get("CLI.Help.GbcThps1ProgramsCommand.Program")
        };
        var command = new Command(CommandName, CliHelp.Get("CLI.Help.GbcThps1ProgramsCommand.Command"));
        command.Arguments.Add(input);
        command.Options.Add(program);
        command.SetAction((result, token) =>
        {
            try
            {
                var path = Path.GetFullPath(result.GetValue(input)!);
                var catalog = GbcThps1ProgramListing.Read(new FileSystemAssetSource(path), token);
                GbcThps1ProgramListing.Write(result.InvocationConfiguration.Output, catalog, result.GetValue(program), token);
                return Task.FromResult(0);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return Task.FromResult(130);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                             or ArgumentException or NotSupportedException)
            {
                result.InvocationConfiguration.Error.WriteLine(error.Message);
                return Task.FromResult(1);
            }
        });
        return command;
    }
}

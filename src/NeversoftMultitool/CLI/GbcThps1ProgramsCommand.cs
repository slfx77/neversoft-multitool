// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

/// <summary>Lists original THPS1 object programs and THPS2 short frame programs.</summary>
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
        command.SetAction(async (result, token) =>
        {
            try
            {
                var path = Path.GetFullPath(result.GetValue(input)!);
                using var cartridge = GbcCartridgeInput.Open(path, token,
                    static length => length is 1_048_576 or GbcThps2FrameProgramCatalog.RomBytes);
                var output = result.InvocationConfiguration.Output;
                var selector = result.GetValue(program);
                if (cartridge.Length == GbcThps2FrameProgramCatalog.RomBytes)
                {
                    var framePrograms = GbcThps2FrameProgramCatalog.LoadFrom(cartridge, token);
                    GbcThps2FrameProgramListing.Write(output, framePrograms, selector, token);
                }
                else
                {
                    var objectPrograms = GbcThps1SpriteProgramCatalog.LoadFrom(cartridge, token);
                    GbcThps1ProgramListing.Write(output, objectPrograms, selector, token);
                }
                return 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return 130;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                             or ArgumentException or NotSupportedException)
            {
                await result.InvocationConfiguration.Error.WriteLineAsync(error.Message).ConfigureAwait(false);
                return 1;
            }
        });
        return command;
    }
}

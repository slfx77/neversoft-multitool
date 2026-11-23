// SPDX-License-Identifier: 0BSD

using System.Buffers;
using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh;
using Slfx77.Multitool.Core.Models.Catalog;
using Slfx77.Multitool.Core.Models.Inspection;

namespace NeversoftMultitool.CLI;

internal static class MeshInspectionCommand
{
    internal static Command CreateInfo()
    {
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.MeshInfo.Input") };
        var json = JsonOption();
        var verbose = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.MeshInfo.Verbose") };
        var command = new Command("info", CliHelp.Get("CLI.Help.MeshInfo.Command"));
        command.Arguments.Add(input);
        command.Options.Add(json);
        command.Options.Add(verbose);
        command.SetAction((parse, token) => RunAsync(parse, token, async () =>
        {
            var result = await MeshInspection.InspectAsync(parse.GetValue(input)!, token).ConfigureAwait(false);
            var outputToken = result.ExitCode == 130 ? CancellationToken.None : token;
            var output = parse.InvocationConfiguration.Output;
            var detailed = parse.GetValue(verbose);
            if (parse.GetValue(json))
                WriteJson(output, writer => ModelInfoJsonFormatter.Write(writer, result, detailed, outputToken));
            else
                ModelInfoTextFormatter.Write(output, result, detailed, outputToken);
            return result.ExitCode;
        }));
        return command;
    }

    internal static Command CreateFormats()
    {
        var json = JsonOption();
        var command = new Command("formats", CliHelp.Get("CLI.Help.MeshFormats.Command"));
        command.Options.Add(json);
        command.SetAction((parse, token) => RunAsync(parse, token, () =>
        {
            var catalog = MeshInspection.Formats(token);
            var output = parse.InvocationConfiguration.Output;
            if (parse.GetValue(json))
                WriteJson(output, writer => ModelFormatJsonFormatter.Write(writer, catalog, token));
            else
                ModelFormatTextFormatter.Write(output, catalog, token);
            return Task.FromResult(0);
        }));
        return command;
    }

    internal static Command CreateDump()
    {
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.MeshInfo.Input") };
        var native = new Option<bool>("--native") { Description = CliHelp.Get("CLI.Help.MeshDump.Native") };
        var command = new Command("dump", CliHelp.Get("CLI.Help.MeshDump.Command"));
        command.Arguments.Add(input);
        command.Options.Add(native);
        command.SetAction((parse, token) => RunAsync(parse, token, async () =>
        {
            using var output = new JsonTextOutput(parse.InvocationConfiguration.Output);
            var result = await MeshInspection.DumpAsync(parse.GetValue(input)!, output, parse.GetValue(native), token)
                .ConfigureAwait(false);
            var error = parse.InvocationConfiguration.Error;
            if (result.Reason is { } reason) await error.WriteLineAsync(reason).ConfigureAwait(false);
            if (result.CleanupFailure is { } cleanup) await error.WriteLineAsync(cleanup).ConfigureAwait(false);
            return result.ExitCode;
        }));
        return command;
    }

    private static Option<bool> JsonOption() =>
        new("--json") { Description = CliHelp.Get("CLI.Help.MeshInfo.Json") };

    private static void WriteJson(TextWriter output, Action<Utf8JsonWriter> format)
    {
        using var destination = new JsonTextOutput(output);
        using var writer = new Utf8JsonWriter((IBufferWriter<byte>)destination, new JsonWriterOptions { Indented = true });
        format(writer);
        writer.Flush();
        output.WriteLine();
    }

    private static async Task<int> RunAsync(ParseResult parse, CancellationToken token, Func<Task<int>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or NotSupportedException)
        {
            await parse.InvocationConfiguration.Error.WriteLineAsync(error.Message).ConfigureAwait(false);
            return 1;
        }
    }
}

using System.CommandLine;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.CLI;

/// <summary>Reports actual executable registrations without opening sources or probing installed codecs.</summary>
public static class CapabilitiesCommand
{
    /// <summary>Gets the invariant command name used by the CLI catalog and banner policy.</summary>
    internal const string CommandName = "capabilities";

    /// <summary>Creates the command without opening standard output until its action is invoked.</summary>
    /// <returns>The command that writes Shared's invariant executable-registration JSON.</returns>
    public static Command Create() => Create(null);

    /// <summary>Creates the production command with an optional borrowed report destination.</summary>
    /// <param name="output">The caller-owned writable output, or null to open standard output during invocation.</param>
    /// <returns>The command using the actual application registry and unchanged Shared report schema.</returns>
    /// <remarks>The action leaves either destination open and forwards the original invocation token.</remarks>
    internal static Command Create(Stream? output)
    {
        var command = new Command(CommandName,
            "Report JSON for registered executable operations and declared requirements; " +
            "not a complete codec catalog or current-machine availability.");
        command.SetAction((_, cancellationToken) => RunAsync(output, cancellationToken));
        return command;
    }

    /// <summary>Writes the registered executables through Shared without acquiring media or output ownership.</summary>
    /// <param name="output">The optional borrowed destination captured by the factory.</param>
    /// <param name="cancellationToken">The original command invocation token.</param>
    /// <returns>Zero after the complete JSON report is flushed to the borrowed destination.</returns>
    /// <exception cref="OperationCanceledException">The invocation is canceled; flushed bytes may remain.</exception>
    /// <exception cref="ArgumentException">The supplied destination is not writable.</exception>
    /// <exception cref="IOException">The destination fails while writing; flushed bytes may remain.</exception>
    private static async Task<int> RunAsync(Stream? output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = output ?? Console.OpenStandardOutput();
        await CapabilityReportWriter.WriteAsync(VideoConversionOperations.Create(), destination, cancellationToken)
            .ConfigureAwait(false);
        return 0;
    }
}

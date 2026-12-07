// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.CLI;

namespace NeversoftMultitool;

/// <summary>The viewer-timing request the application reads at launch, and what the run reports back.</summary>
/// <remarks>
///     The command creates it from the parsed verb and hands it to the application in code; nothing is read from the
///     environment or from settings. Every member is used on the application's UI thread while the window runs, and
///     by the command after the application has exited.
/// </remarks>
internal sealed class ViewerTimingStartup
{
    /// <summary>Holds a checked plan for the application to run.</summary>
    /// <param name="plan">The parsed and checked command values.</param>
    /// <exception cref="ArgumentNullException">The plan is null.</exception>
    internal ViewerTimingStartup(ViewerTimingPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Plan = plan;
    }

    /// <summary>Gets the files, output, timed span and window size to run.</summary>
    internal ViewerTimingPlan Plan { get; }

    /// <summary>Gets the measurement and skipped rows written so far.</summary>
    internal int WrittenRows { get; private set; }

    /// <summary>Gets the description of the first failure, or null while nothing has failed.</summary>
    internal string? Failure { get; private set; }

    /// <summary>Gets the process exit code the run has earned so far.</summary>
    internal int ExitCode => Plan.ExitCode(WrittenRows, Failure is not null);

    /// <summary>Counts one written measurement or skipped row.</summary>
    internal void RecordRow() => WrittenRows++;

    /// <summary>Records a failure; the first one is kept as the run's cause.</summary>
    /// <param name="failure">The failure, which stops the run.</param>
    internal void Fail(Exception failure) => Failure ??= ViewerTimingRows.Describe(failure);
}

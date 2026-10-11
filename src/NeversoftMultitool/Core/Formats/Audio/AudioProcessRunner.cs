using System.Diagnostics;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Preserves the audio runner contract while Shared owns the process and diagnostic pipe implementation.</summary>
/// <remarks>Inputs and output files remain caller-owned. Neither entry enables stdout capture; the owning entry
/// retains failed process retirement so conversion callers can keep dependent files and source leases alive.</remarks>
internal static class AudioProcessRunner
{
    internal const int MaximumRetainedErrorCharacters = MediaProcessRunner.MaximumRetainedErrorCharacters;

    /// <summary>Runs conversion through Shared's retained process owner while preserving the original audio result.</summary>
    /// <param name="startInfo">Hidden stderr-only process using literal ArgumentList entries.</param>
    /// <param name="cancellationToken">Original execution token, including an existing mobile deadline when applicable.</param>
    /// <param name="shutdownTimeout">Existing completion grace, separate from a whole-run deadline.</param>
    /// <returns>The original exit code and bounded diagnostics after actual retirement.</returns>
    /// <remarks>Failed retirement remains attached to the thrown failure; callers retain stages and inputs until retry.</remarks>
    internal static async Task<AudioProcessResult> RunOwnedAsync(ProcessStartInfo startInfo,
        CancellationToken cancellationToken, TimeSpan? shutdownTimeout = null)
    {
        var result = await MediaProcessRunner.RunOwnedAsync(startInfo, completionGrace: shutdownTimeout,
            diagnosticName: "Audio", cancellationToken: cancellationToken).ConfigureAwait(false);
        return new AudioProcessResult(result.ExitCode, result.StandardError);
    }

    /// <summary>Runs the existing stderr-only audio profile through the shared process lifecycle.</summary>
    /// <param name="startInfo">The existing literal executable arguments and audio pipe settings.</param>
    /// <param name="cancellationToken">Caller cancellation, checked before all configuration validation.</param>
    /// <param name="shutdownTimeout">Existing optional completion grace, not an overall conversion deadline.</param>
    /// <returns>The original audio result fields without adding stdout or changing exit-code interpretation.</returns>
    /// <exception cref="ArgumentException">The configuration enables unsupported shell, window or pipe settings.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The completion grace is outside its existing supported range.</exception>
    internal static async Task<AudioProcessResult> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken,
        TimeSpan? shutdownTimeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(startInfo);
        if (startInfo.UseShellExecute || !startInfo.RedirectStandardError || !startInfo.CreateNoWindow
            || startInfo.RedirectStandardInput || startInfo.RedirectStandardOutput)
        {
            throw new ArgumentException(
                "Audio processes require UseShellExecute=false, CreateNoWindow=true, redirected stderr, " +
                "and no redirected stdin or stdout.", nameof(startInfo));
        }
        var completionGrace = shutdownTimeout ?? TimeSpan.FromSeconds(30);
        if (completionGrace <= TimeSpan.Zero || completionGrace.TotalMilliseconds > uint.MaxValue - 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(shutdownTimeout));
        }

        var result = await MediaProcessRunner.RunAsync(startInfo,
            new MediaProcessOptions(completionGrace: completionGrace, diagnosticName: "Audio"), cancellationToken)
            .ConfigureAwait(false);
        return new AudioProcessResult(result.ExitCode, result.StandardError);
    }
}

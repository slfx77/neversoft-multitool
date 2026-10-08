using System.Diagnostics;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Preserves the audio runner contract while Shared owns the process and diagnostic pipe implementation.</summary>
/// <remarks>Inputs and output files remain caller-owned. This compatibility entry point does not enable stdout capture.</remarks>
internal static class AudioProcessRunner
{
    internal const int MaximumRetainedErrorCharacters = MediaProcessRunner.MaximumRetainedErrorCharacters;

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
            throw new ArgumentOutOfRangeException(nameof(shutdownTimeout));

        var result = await MediaProcessRunner.RunAsync(startInfo,
            new MediaProcessOptions(completionGrace: completionGrace, diagnosticName: "Audio"), cancellationToken)
            .ConfigureAwait(false);
        return new AudioProcessResult(result.ExitCode, result.StandardError);
    }
}

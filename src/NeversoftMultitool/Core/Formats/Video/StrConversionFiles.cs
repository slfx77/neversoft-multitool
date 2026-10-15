namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Retires only STR-generated scratch and failed direct output before the original input stream.</summary>
/// <remarks>Ordinary cleanup remains best effort. A retained process failure enables strict, retryable deletion
/// before the source may close; successful MP4 output is never adopted as a temporary stage.</remarks>
/// <param name="outputPath">The direct destination whose failed-conversion deletion policy is retained.</param>
internal sealed class StrConversionFiles(string outputPath) : IAsyncDisposable
{
    /// <summary>The original direct MP4 destination, never a publication stage.</summary>
    internal string OutputPath { get; } = outputPath;

    /// <summary>The exclusively generated GUID scratch directory, assigned before audio preparation.</summary>
    internal string? ScratchDirectory { get; set; }

    /// <summary>Whether the legacy failed-conversion policy removes the direct output.</summary>
    internal bool DeleteOutput { get; set; }

    private bool _strictRetirement;
    private bool _outputRetired;
    private bool _scratchRetired;

    /// <summary>Requires generated paths to retire successfully before the source can be released.</summary>
    internal void RequireRetirement()
    {
        DeleteOutput = true;
        _strictRetirement = true;
    }

    /// <summary>Deletes the configured generated paths; strict retries skip each path whose deletion already succeeded.</summary>
    /// <returns>Completion after required deletions, without releasing the separately ordered source.</returns>
    public ValueTask DisposeAsync()
    {
        if (!_strictRetirement)
        {
            if (DeleteOutput)
            {
                StrConverter.TryDeleteFile(OutputPath);
            }
            StrConverter.TryDeleteDirectory(ScratchDirectory);
            return ValueTask.CompletedTask;
        }
        if (DeleteOutput && !_outputRetired)
        {
            File.Delete(OutputPath);
            _outputRetired = true;
        }
        if (!_scratchRetired)
        {
            if (ScratchDirectory != null && Directory.Exists(ScratchDirectory))
            {
                Directory.Delete(ScratchDirectory, recursive: true);
            }
            _scratchRetired = true;
        }
        return ValueTask.CompletedTask;
    }
}

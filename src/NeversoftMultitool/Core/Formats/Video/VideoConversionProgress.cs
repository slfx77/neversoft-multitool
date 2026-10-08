namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Reports converter progress inline so the UI owner can reject obsolete notifications before dispatch.</summary>
/// <param name="report">The synchronous observer, retained until the owning job and its callbacks finish.</param>
internal sealed class VideoConversionProgress(Action<double> report) : IProgress<double>
{
    /// <summary>Invokes the retained observer on the reporting thread without a thread-pool backlog.</summary>
    /// <param name="value">The converter's unchanged fractional progress.</param>
    public void Report(double value) => report(value);
}

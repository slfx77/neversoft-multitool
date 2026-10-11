using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Runs a supplied clip callback through the real batch operation without reading game assets or writing files.</summary>
internal sealed class GbaClipExportTestOperation : IExecutableOperation<GbaClipExportRequest, GbaClipExportResult>
{
    private readonly Func<GbaClipExportRequest, CancellationToken, Task<GbaClipExportResult>> _execute;

    /// <summary>Captures the test's handler, including explicit asynchronous publication and failure boundaries.</summary>
    /// <param name="execute">The per-clip callback used by production Shared sequencing.</param>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    internal GbaClipExportTestOperation(Func<GbaClipExportRequest, CancellationToken, Task<GbaClipExportResult>> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _execute = execute;
    }

    /// <summary>Forwards the original clip and token without changing the callback's result or failure.</summary>
    /// <param name="request">The exact planned clip occurrence.</param>
    /// <param name="cancellationToken">The original batch token.</param>
    /// <returns>The callback's unchanged task.</returns>
    /// <exception cref="Exception">The callback's original synchronous or asynchronous failure propagates.</exception>
    public Task<GbaClipExportResult> ExecuteAsync(GbaClipExportRequest request,
        CancellationToken cancellationToken = default) => _execute(request, cancellationToken);
}

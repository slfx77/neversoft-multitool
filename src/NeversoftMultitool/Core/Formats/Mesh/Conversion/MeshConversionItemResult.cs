namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Confirmed mesh conversion accounting without retaining model or rendered payloads.</summary>
/// <param name="Triangles">The successful export's triangle count, or zero for a failed item.</param>
/// <param name="Error">The original per-item failure, or null after the full requested export returns normally.</param>
internal sealed record MeshConversionItemResult(int Triangles, Exception? Error)
{
    /// <summary>Gets confirmed output paths, including successful writes preceding a later failure or cancellation.</summary>
    /// <remarks>The batch supplies an independent read-only snapshot; the default contains no outputs.</remarks>
    public IReadOnlyList<string> OutputPaths { get; init; } = [];

    /// <summary>Gets complete diagnostics from confirmed writer results, including numerical conversion-loss bounds.</summary>
    /// <remarks>The batch snapshots these strings independently before later failure, cancellation or writer mutation.</remarks>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Retains validated video metadata and source extents without compressed payloads.</summary>
/// <param name="Header">Validated original video timing and dimensions.</param>
/// <param name="Variant">The complete filename/tag classification.</param>
/// <param name="FramesOffset">First possible FRAM after HEAD.</param>
/// <param name="SourceLength">Stable extent scanned by the owner.</param>
/// <param name="FirstVideoChunk">Extent of the first admitted VIDD.</param>
internal sealed record Vid1PosterScan(Vid1VideoHeader Header, Vid1VideoVariant Variant,
    long FramesOffset, long SourceLength, Vid1PosterChunk FirstVideoChunk);

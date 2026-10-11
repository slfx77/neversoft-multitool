namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains confirmed output accounting or the original per-clip skip diagnostic without a model payload.</summary>
/// <param name="Export">Original writer result; empty for a skipped clip.</param>
/// <param name="SkipReason">Untranslated conversion diagnostic, or null when the writer produced output.</param>
internal sealed record GbaClipExportResult(MeshExportResult Export, string? SkipReason);

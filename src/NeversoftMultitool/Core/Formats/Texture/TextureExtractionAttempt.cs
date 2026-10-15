namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Retains the original GUI texture result and an optional recovered exception for post-receipt diagnostics.</summary>
/// <param name="Result">The established logical counts, skip flag and success result.</param>
/// <param name="Failure">The original recovered exception, or null after an ordinary exporter return.</param>
internal sealed record TextureExtractionAttempt(TextureExtractionResult Result, Exception? Failure = null);

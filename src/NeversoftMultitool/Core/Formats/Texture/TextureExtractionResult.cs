namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Preserves the existing logical-texture counts and format-specific completion state.</summary>
/// <param name="TotalTextures">Logical textures recognized by the existing exporter.</param>
/// <param name="TexturesWritten">Logical textures written; companion mip files retain the original counting policy.</param>
/// <param name="Skipped">Whether the format reports that this input was skipped.</param>
/// <param name="Success">The existing exporter success flag, independent of a skipped result.</param>
/// <param name="ErrorMessage">An existing format reader or I/O failure message, when available.</param>
internal sealed record TextureExtractionResult(
    int TotalTextures,
    int TexturesWritten,
    bool Skipped,
    bool Success,
    string? ErrorMessage = null);

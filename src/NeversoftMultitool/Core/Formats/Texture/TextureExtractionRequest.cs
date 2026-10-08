namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Captures an existing texture input and export options without owning its source.</summary>
/// <param name="Source">The exact source retained by the caller, including its archive and companion identity.</param>
/// <param name="FileName">The original input name used for format-specific output names.</param>
/// <param name="RelativePath">The original relative path used by applicable image exporters.</param>
/// <param name="Format">The already-detected texture format.</param>
/// <param name="OutputDirectory">The captured destination directory.</param>
/// <param name="CreateSubdirectories">Whether applicable formats create their established per-input directories.</param>
/// <param name="WriteDds">Whether PSX extraction includes DDS output.</param>
/// <param name="WriteMipAtlas">Whether PSX extraction includes its mip atlas.</param>
/// <param name="UseFileStream">Preserves the PSX CLI's loose-file streaming and returned I/O-error policy; other callers borrow source bytes.</param>
/// <param name="OutputStem">An optional preplanned NGC output stem; null preserves the original filename-based naming.</param>
internal sealed record TextureExtractionRequest(
    AssetSource Source,
    string FileName,
    string RelativePath,
    TextureFileFormat Format,
    string OutputDirectory,
    bool CreateSubdirectories,
    bool WriteDds,
    bool WriteMipAtlas,
    bool UseFileStream = false,
    string? OutputStem = null);

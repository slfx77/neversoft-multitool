namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Captures an existing texture input and export options without owning its source.</summary>
/// <param name="Source">The exact source retained by the caller, including its archive and companion identity.</param>
/// <param name="FileName">The original input name used for format-specific output names.</param>
/// <param name="RelativePath">The original relative path used by applicable image exporters.</param>
/// <param name="Format">The already-detected texture format, or the loose-file Xbox texture-family reader policy.</param>
/// <param name="OutputDirectory">The captured destination directory.</param>
/// <param name="CreateSubdirectories">Whether applicable formats create their established per-input directories.</param>
/// <param name="WriteDds">Whether PSX extraction includes DDS output.</param>
/// <param name="WriteMipAtlas">Whether PSX extraction includes its mip atlas.</param>
/// <param name="UseFileStream">Preserves the PSX CLI's loose-file streaming and returned I/O-error policy; the Xbox family retains its own physical-file reader policy.</param>
/// <param name="OutputStem">An optional preplanned NGC or Xbox texture-family output stem; null preserves that route's original filename-based naming.</param>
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

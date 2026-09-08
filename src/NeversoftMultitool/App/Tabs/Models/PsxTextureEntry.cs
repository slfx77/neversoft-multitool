namespace NeversoftMultitool;

/// <summary>
///     Child row representing a single texture within a PSX file.
/// </summary>
public sealed class PsxTextureEntry : IListEntry
{
    public required PsxFileEntry Parent { get; init; }
    public required uint NameHash { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string PaletteType { get; init; }
    public required int Index { get; init; }
    public string? ResolvedName { get; init; }
    public string? ImageKind { get; init; }
    public int? SourceContextIndex { get; init; }
    public int? SourceFrameIndex { get; init; }
    public int? SourceClothingIndex { get; init; }
    public int? FontSheetIndex { get; init; }
    public int? PaletteStyleIndex { get; init; }
    public int? PixelOriginOffsetX { get; init; }
    public int? PixelOriginOffsetY { get; init; }
    public int? ObjectAnchorX { get; init; }
    public int? ObjectAnchorY { get; init; }
    public string? CoordinatePolicy { get; init; }

    public string? AnchorDisplay => ObjectAnchorX is { } x && ObjectAnchorY is { } y
        ? $"Object anchor: ({x}, {y}) · canvas origin: ({PixelOriginOffsetX}, {PixelOriginOffsetY})"
        : null;

    public string ParentFileName => Parent.FileName;

    public string HashDisplay => $"0x{NameHash:X8}";
    public string DimensionsDisplay => $"{Width}x{Height}";
    public string NameDisplay => ResolvedName ?? HashDisplay;
    public bool IsChildEntry => true;
}

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A carved GBA level: its generation's native record plus the ROM it dereferences into
///     (the <c>rom.gbarom</c> companion). Geometry is the cartridge-derived
///     collision surface; the texture is the level's own pre-baked isometric art.
/// </summary>
public sealed record GbaLevelNativeSource(
    byte[] Record,
    byte[] Rom,
    int TrueRecordOffset,
    string LevelName,
    string LevelLocation)
    : ModelNativeSource(ModelSourceKind.GbaLevel)
{
    /// <summary>The cartridge art origin used to project the prepared surface. Null for a centered approximation.</summary>
    internal (double X, double Y)? StoredArtOrigin { get; set; }
}

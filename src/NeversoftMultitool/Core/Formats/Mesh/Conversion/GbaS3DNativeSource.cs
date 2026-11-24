using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A carved THUG / THUG2 / American Sk8land model: its 0x94-byte <c>S3D</c>
///     header plus the ROM companion the geometry and pose stream live in. The
///     header IS the record, so the parser re-locates the model by matching those
///     bytes — this generation has no fixed-size directory entry to carve.
///     Shares <see cref="ModelSourceKind.GbaModel" /> with the three earlier
///     carts; the parser tells them apart by record length.
/// </summary>
public sealed record GbaS3DNativeSource(byte[] Record, byte[] Rom)
    : ModelNativeSource(ModelSourceKind.GbaModel)
{
    internal GbaS3DProRoster.Pro? Pro { get; init; }
    public int ProIndex => Pro?.Index ?? 0;
    internal GbaSkaterPortrait? Portrait { get; set; }
}

using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     An original THPS3 GBA rider directory or named skater record and its source cartridge.
/// </summary>
public sealed record GbaThps3RiderNativeSource(byte[] Record, byte[] Rom)
    : ModelNativeSource(ModelSourceKind.GbaModel)
{
    internal GbaThps3ProRoster.Pro? Pro { get; init; }
    internal GbaSkaterPortrait? Portrait { get; set; }
}

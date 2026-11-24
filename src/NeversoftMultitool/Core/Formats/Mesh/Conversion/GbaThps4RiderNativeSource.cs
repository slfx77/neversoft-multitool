using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A THPS4 GBA directory record or named pro stat record and its source cartridge.
/// </summary>
public sealed record GbaThps4RiderNativeSource(byte[] Record, byte[] Rom)
    : ModelNativeSource(ModelSourceKind.GbaModel)
{
    internal GbaThps4ProRoster.Pro? Pro { get; init; }
    internal GbaSkaterPortrait? Portrait { get; set; }
}

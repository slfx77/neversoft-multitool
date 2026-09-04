namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A carved THPS4 GBA model: its 8-byte directory record plus the ROM
///     companion the section table, geometry and pose stream live in. Shares the
///     <see cref="ModelSourceKind.GbaModel" /> kind with THPS2's skater and
///     THPS3's rider — the parser tells the three apart by record length.
/// </summary>
public sealed record GbaThps4RiderNativeSource(byte[] Record, byte[] Rom)
    : ModelNativeSource(ModelSourceKind.GbaModel);

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Structured executable layout describing runtime owner selectors and
///     optional per-owner active-state fields. It does not, by itself, bind a
///     carved cue bank to the live owner at playback time.
/// </summary>
public sealed record N64CompiledSfxCueOwnerLayout(
    uint OwnerIndexRamAddress,
    int DescriptorTableOffset,
    uint DescriptorTableRamAddress,
    int DescriptorEntryStride,
    uint? ActiveRecordBaseRamAddress,
    int? ActiveRecordStride,
    int? ActiveRecordFieldOffset);

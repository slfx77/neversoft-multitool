namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Preserves filename precedence and the complete frame-tag census used by the VID1 reader.</summary>
internal sealed class Vid1VariantClassifier
{
    private readonly string? _baseName;
    private long _longFormCount;
    private long _atviCount;

    /// <summary>Retains the original basename, including its existing filename-based variant overrides.</summary>
    /// <param name="sourceName">Original entry name or null when unavailable.</param>
    internal Vid1VariantClassifier(string? sourceName) => _baseName = Path.GetFileNameWithoutExtension(sourceName);

    /// <summary>Adds one tag without retaining the corresponding frame or bitstream.</summary>
    /// <param name="tag">The big-endian tag at offset six in a VIDD payload.</param>
    internal void Add(ushort tag)
    {
        if (tag is 0x2002 or 0x4014 or 0x4024 or 0x5014 or 0x5024 or 0x5044) _longFormCount++;
        if (tag is 0x4016 or 0x5016 or 0x8026 or 0x8029 or 0x8046) _atviCount++;
    }

    /// <summary>Gets the legacy filename override or tag majority, favoring long form on a nonzero tie.</summary>
    internal Vid1VideoVariant Variant =>
        string.Equals(_baseName, "atvi", StringComparison.OrdinalIgnoreCase) ? Vid1VideoVariant.ThawAtvi :
        string.Equals(_baseName, "intro", StringComparison.OrdinalIgnoreCase) ? Vid1VideoVariant.ThawLongForm :
        _atviCount > _longFormCount && _atviCount > 0 ? Vid1VideoVariant.ThawAtvi :
        _longFormCount > 0 ? Vid1VideoVariant.ThawLongForm : Vid1VideoVariant.Unknown;
}

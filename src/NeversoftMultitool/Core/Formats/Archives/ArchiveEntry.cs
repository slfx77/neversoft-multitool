namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Represents a single file entry within an archive (WAD, PKR, PRE, DDX, or BON).
/// </summary>
public sealed class ArchiveEntry
{
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";
    public long Size { get; set; }
    public long Offset { get; set; }
    public bool IsCompressed { get; set; }
    public long CompressedSize { get; set; }
    public uint Crc { get; set; }

    /// <summary>
    ///     Exact companion HED basenames that reference this entry in a language-indexed
    ///     WAD union. These are selector identities, not inferred spoken languages:
    ///     Proving Ground Wii's e/i indexes both select English audio. Empty for other routes.
    /// </summary>
    public IReadOnlyList<string> WadIndexNames { get; init; } = [];

    /// <summary>
    ///     Raw PAK entry type hash at header offset +0x00, decoded in the source byte order.
    ///     Zero for entries from other archive formats.
    /// </summary>
    public uint PakTypeHash { get; init; }

    /// <summary>
    ///     Raw PAK entry checksum at header offset +0x0C, decoded in the source byte order.
    ///     Its meaning is archive/platform-specific: it may identify a runtime asset or a
    ///     filename. Consumers must establish those semantics before using it as an identity;
    ///     it does not replace the existing name-selection <see cref="Crc" />.
    ///     Zero for entries from other archive formats or an unset PAK field.
    /// </summary>
    public uint PakAssetChecksum { get; init; }

    /// <summary>
    ///     Raw PAK header word at +0x10. Project 8 PS3 stores the full resource key
    ///     here; paired VRAM entries reference it through +0x18. Other platforms
    ///     retain their existing naming interpretation and <see cref="Crc" />.
    /// </summary>
    public uint PakFullNameChecksum { get; init; }

    /// <summary>Original PAK basename key at +0x14, retained separately from the generated archive entry name.</summary>
    public uint PakNameChecksum { get; init; }

    /// <summary>
    ///     Raw PAK header word at +0x18, decoded in the source byte order. THAW PS2
    ///     resource loading uses it as a parent resource checksum; other platforms
    ///     require their own interpretation. Zero for other archives or an unset field.
    /// </summary>
    public uint PakParentChecksum { get; init; }

    /// <summary>Original PAK entry flags at header +0x1C, including the THAW PS2 sky-loading bit.</summary>
    public uint PakFlags { get; init; }

    /// <summary>
    ///     True when the entry's data lives in a companion data file
    ///     (GC PAK entries without the 0x80000000 in-pak flag).
    /// </summary>
    public bool InCompanion { get; set; }

    /// <summary>
    ///     Full path including directory prefix.
    /// </summary>
    public string FullName => string.IsNullOrEmpty(Directory) ? Name : $"{Directory}/{Name}";
}

namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     Archive backends the converter tabs can enumerate and read entries from
///     without a temp-extract step. Detection lives in
///     <see cref="Archives.ArchiveTypeDetector" />.
/// </summary>
public enum ArchiveAssetType
{
    Wad,
    Pre,
    CompressedPre,
    Pkr,
    Pak,
    Ddx,
    Bon,
    Zip,
    Cut,

    /// <summary>
    ///     N64 .z64 ROM opened as its carved asset tree. Entries are
    ///     decompress+reassemble+carve products (not byte ranges of the ROM),
    ///     so the backend materializes them at open.
    /// </summary>
    N64,

    /// <summary>
    ///     Nintendo DS .nds ROM opened as its Nitro filesystem. Entries are plain
    ///     contiguous byte ranges (FAT start/end), so the disk-backed backend
    ///     serves them with no carve/decompress step.
    /// </summary>
    Nds,

    /// <summary>
    ///     Vicarious Visions DS GOB container: a .gob data blob plus its companion
    ///     .gfc index. An entry is a CHAIN of separately-compressed chunks rather
    ///     than one byte range, so Offset is the index's file number, not a byte
    ///     offset, and decoding happens inside GobArchiveFileSystem.
    /// </summary>
    Gob,

    /// <summary>
    ///     Nintendo Nitro SDK SDAT sound archive. Entries are plain byte ranges of
    ///     the FILE block, named from the archive's own SYMB table.
    /// </summary>
    Sdat,

    /// <summary>
    ///     Vicarious Visions GBA Tony Hawk ROM opened as its carved level tree
    ///     (one 0x15C level record per level plus the ROM companion the records
    ///     dereference into). Entries are materialized at open, like N64.
    /// </summary>
    Gba,

    /// <summary>Java/J2ME ZIP package with a central-directory-backed reader.</summary>
    Jar,

    /// <summary>Project 8 / Proving Ground J2ME resource ID/type table.</summary>
    J2meResource,

    /// <summary>THPS4 Zodiac THSL.dat file table.</summary>
    Zodiac,

    /// <summary>American Wasteland J2ME numerically split JAMDAT bundle.</summary>
    Jamdat,

    /// <summary>N-Gage DTRZ directory and trailerless DEFLATE members.</summary>
    Dtrz
}

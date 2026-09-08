namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>
///     One stored chunk of a GOB file. <see cref="NextChunk" /> links the chunks of
///     a single logical file into a chain terminated by <see cref="GobIndex.ChainEnd" />;
///     a chunk's bytes may be shared by several chains (Sk8land dedups 11,633 of its
///     18,540 chunks onto 6,907 distinct blobs).
/// </summary>
public readonly record struct GobChunk(uint StoredSize, uint Offset, ushort NextChunk, byte Codec, uint Checksum);

namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>
///     One logical file. <see cref="NameCrc" /> is the container's only identity — a
///     CRC-32 of the lowercased name, resolved through <see cref="GobNames" />.
/// </summary>
public readonly record struct GobFile(uint NameCrc, uint UncompressedSize, uint FirstChunk);

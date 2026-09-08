namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>Reads <paramref name="destination" />.Length bytes of the .gob at <paramref name="offset" />.</summary>
public delegate void GobDataReader(long offset, Span<byte> destination);

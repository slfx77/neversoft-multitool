namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One tone attribute row, engine field names.</summary>
public readonly record struct VabTone(
    byte Volume,
    byte Pan,
    byte Centre,
    byte Shift,
    byte MinNote,
    byte MaxNote,
    ushort Adsr1,
    ushort Adsr2,
    short VagIndex);

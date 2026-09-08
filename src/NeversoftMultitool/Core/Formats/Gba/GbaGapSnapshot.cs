namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>One named gap from the cartridge's own gap table.</summary>
public sealed record GbaGapSnapshot(int Id, string Name, int Score, string? Category, uint Flags);

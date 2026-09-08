namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PathEvent(int Offset, int Kind, int StartDistance, int Length, string PayloadHex);

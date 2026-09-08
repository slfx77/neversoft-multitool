namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBackdrop(int Index, byte[] UpperColor, byte[] LowerColor, PgSceneImage? Image);

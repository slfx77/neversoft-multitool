namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgImageBank(int Slot, int AtlasResource, int OffsetsResource, IReadOnlyList<PgSceneImage> Images);

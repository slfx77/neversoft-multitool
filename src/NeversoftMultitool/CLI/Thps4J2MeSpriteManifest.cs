using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record Thps4J2MeSpriteManifest(
    string Source,
    IReadOnlyDictionary<string, string> SourceSha256,
    int CellWidth,
    int CellHeight,
    IReadOnlyList<byte> RawStarts,
    IReadOnlyList<Thps4J2MeSprite> Sprites,
    IReadOnlyList<Thps4J2MeExportAnimation> Animations,
    string Timing,
    string Notes)
{
    public int BoxBytes { get; init; }
}

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletViewDraw(
    int Order,
    string Kind,
    int SourceIndex,
    int ImageIndex,
    int ImageX,
    int ImageY,
    int ClipX,
    int ClipY,
    int ClipWidth,
    int ClipHeight);

using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletSprite(
    int Index,
    int FileOffset,
    int ImageIndex,
    string ImageName,
    short RawSourceX,
    int SourceX,
    short SourceY,
    int Width,
    int Height,
    int OriginX,
    int OriginY,
    sbyte UnusedA,
    sbyte UnusedB,
    sbyte RawOriginX,
    sbyte RawOriginY,
    [property: JsonIgnore] byte[] Pixels);

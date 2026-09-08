using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneImage(
    int Index,
    int ResourceId,
    int Offset,
    int RecordLength,
    int EncodedLength,
    int Width,
    int Height,
    string EncodedSha256,
    [property: JsonIgnore] byte[] Pixels)
{
    public int End => Offset + RecordLength;
    public bool Missing => Width == 0 || Height == 0;
    public string RgbaSha256 => Missing ? "" : Convert.ToHexStringLower(SHA256.HashData(Pixels));
}

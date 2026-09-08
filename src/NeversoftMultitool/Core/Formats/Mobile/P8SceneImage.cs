using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8SceneImage(
    int Slot,
    int Id,
    int ResourceId,
    int Offset,
    int EncodedLength,
    int Width,
    int Height,
    [property: JsonIgnore] byte[] Pixels)
{
    public bool Missing => Width == 0;
    public string? FileName => Missing ? null : $"images/bank_{Slot:D2}/image_{Id:D3}.png";
    public string? RgbaSha256 => Missing ? null : Convert.ToHexStringLower(SHA256.HashData(Pixels));
}

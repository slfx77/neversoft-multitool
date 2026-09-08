using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugImage(string Name, int Width, int Height, [property: JsonIgnore] byte[] Pixels);

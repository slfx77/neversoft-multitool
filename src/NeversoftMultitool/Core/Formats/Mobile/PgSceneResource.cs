using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneResource(int ResourceId, string Sha256, [property: JsonIgnore] byte[] Bytes);

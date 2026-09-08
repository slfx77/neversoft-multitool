using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Thps4J2meSpriteManifest))]
[JsonSerializable(typeof(List<Thps4J2meSpriteReport>))]
internal sealed partial class Thps4J2meSpriteJsonContext : JsonSerializerContext
{
}

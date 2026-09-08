using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Thps4J2MeSpriteManifest))]
[JsonSerializable(typeof(List<Thps4J2MeSpriteReport>))]
internal sealed partial class Thps4J2MeSpriteJsonContext : JsonSerializerContext
{
}

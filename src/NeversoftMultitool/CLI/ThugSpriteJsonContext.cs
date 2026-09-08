using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugAnimationManifest))]
[JsonSerializable(typeof(ThugSpriteManifest))]
internal sealed partial class ThugSpriteJsonContext : JsonSerializerContext
{
}

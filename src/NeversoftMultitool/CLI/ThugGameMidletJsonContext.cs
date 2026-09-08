using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugGameMidletResourceManifest))]
[JsonSerializable(typeof(ThugGameMidletAnimationManifest))]
[JsonSerializable(typeof(ThugGameMidletSpriteManifest))]
[JsonSerializable(typeof(ThugGameMidletEmbeddedAudioManifest))]
internal sealed partial class ThugGameMidletJsonContext : JsonSerializerContext
{
}

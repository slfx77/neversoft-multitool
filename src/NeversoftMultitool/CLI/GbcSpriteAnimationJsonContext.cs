using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcSpriteAnimationCommand.Manifest))]
internal sealed partial class GbcSpriteAnimationJsonContext : JsonSerializerContext;

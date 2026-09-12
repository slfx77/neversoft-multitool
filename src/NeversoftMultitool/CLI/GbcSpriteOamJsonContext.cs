using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcSpriteOamCommand.Manifest))]
internal sealed partial class GbcSpriteOamJsonContext : JsonSerializerContext;

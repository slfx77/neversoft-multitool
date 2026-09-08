using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcSpritesCommand.Manifest))]
internal sealed partial class GbcSpritesJsonContext : JsonSerializerContext;

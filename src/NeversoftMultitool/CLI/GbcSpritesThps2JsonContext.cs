using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcSpritesCommand.Thps2Metadata))]
internal sealed partial class GbcSpritesThps2JsonContext : JsonSerializerContext;

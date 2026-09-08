using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcSpritesThps3Export.Metadata))]
internal sealed partial class GbcSpritesThps3JsonContext : JsonSerializerContext;

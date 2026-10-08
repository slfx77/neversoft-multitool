using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcTerrainCommand.Manifest))]
internal sealed partial class GbcTerrainJsonContext : JsonSerializerContext;

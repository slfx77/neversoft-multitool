using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcLevelsCommand.Manifest))]
internal sealed partial class GbcLevelsJsonContext : JsonSerializerContext;

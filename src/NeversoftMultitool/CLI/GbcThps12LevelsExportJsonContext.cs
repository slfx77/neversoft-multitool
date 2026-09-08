using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcThps12LevelsExport.Manifest))]
internal sealed partial class GbcThps12LevelsExportJsonContext : JsonSerializerContext;

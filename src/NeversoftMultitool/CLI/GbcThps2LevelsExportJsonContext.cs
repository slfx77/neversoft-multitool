using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcThps2LevelCatalog))]
internal sealed partial class GbcThps2LevelsExportJsonContext : JsonSerializerContext;

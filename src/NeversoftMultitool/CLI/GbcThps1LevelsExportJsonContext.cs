using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcThps1LevelCatalog))]
internal sealed partial class GbcThps1LevelsExportJsonContext : JsonSerializerContext;

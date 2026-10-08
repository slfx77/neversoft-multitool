using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcMapCopiesCommand.Manifest))]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps3MapCopyCatalog.Source), TypeInfoPropertyName = "CopySource")]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps3LevelCatalog.Source), TypeInfoPropertyName = "LevelSource")]
internal sealed partial class GbcMapCopiesJsonContext : JsonSerializerContext;

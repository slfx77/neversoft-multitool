using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcBitmapsCommand.Thps3HighColorMetadata))]
internal sealed partial class GbcThps3HighColorJsonContext : JsonSerializerContext;

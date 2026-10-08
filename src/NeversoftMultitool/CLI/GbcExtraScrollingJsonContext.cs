using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcBitmapsCommand.ExtraScrollingMetadata))]
internal sealed partial class GbcExtraScrollingJsonContext : JsonSerializerContext;

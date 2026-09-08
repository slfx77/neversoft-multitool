using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ZodiacPedestriansCommand.Manifest))]
internal sealed partial class ZodiacPedestriansJsonContext : JsonSerializerContext;

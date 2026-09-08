using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ZodiacFontsCommand.Manifest))]
internal sealed partial class ZodiacFontsJsonContext : JsonSerializerContext;

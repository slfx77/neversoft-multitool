using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ZodiacAnimationCommand.Manifest))]
internal sealed partial class ZodiacAnimationJsonContext : JsonSerializerContext;

using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ZodiacActorSceneCommand.Manifest))]
internal sealed partial class ZodiacActorSceneJsonContext : JsonSerializerContext;

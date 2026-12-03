using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8SceneManifest))]
[JsonSerializable(typeof(P8SceneEventReport))]
internal sealed partial class P8SceneJsonContext : JsonSerializerContext;

using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8PoseRenderManifest))]
internal sealed partial class P8PoseRenderJsonContext : JsonSerializerContext;

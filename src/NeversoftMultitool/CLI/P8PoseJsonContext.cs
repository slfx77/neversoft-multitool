using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8PoseManifest))]
[JsonSerializable(typeof(P8PoseData))]
internal sealed partial class P8PoseJsonContext : JsonSerializerContext;

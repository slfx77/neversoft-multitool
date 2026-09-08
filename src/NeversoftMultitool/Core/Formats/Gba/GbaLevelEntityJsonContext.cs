using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Gba;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GbaLevelEntityManifest))]
internal sealed partial class GbaLevelEntityJsonContext : JsonSerializerContext;

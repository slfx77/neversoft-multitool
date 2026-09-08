using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Audio;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SmafAudioManifest))]
internal sealed partial class SmafAudioJsonContext : JsonSerializerContext;

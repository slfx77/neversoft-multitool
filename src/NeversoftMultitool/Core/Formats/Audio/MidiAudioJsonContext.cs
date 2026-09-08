using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Audio;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MidiAudioManifest))]
internal sealed partial class MidiAudioJsonContext : JsonSerializerContext;

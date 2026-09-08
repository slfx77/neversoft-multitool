using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcAudioStreamsCommand.Manifest))]
[JsonSerializable(typeof(GbcAudioStreamsCommand.Trace))]
internal sealed partial class GbcAudioStreamsJsonContext : JsonSerializerContext;

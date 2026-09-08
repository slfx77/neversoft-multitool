using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcAudioEventsCommand.Manifest))]
[JsonSerializable(typeof(GbcAudioEventsCommand.Events))]
internal sealed partial class GbcAudioEventsJsonContext : JsonSerializerContext;

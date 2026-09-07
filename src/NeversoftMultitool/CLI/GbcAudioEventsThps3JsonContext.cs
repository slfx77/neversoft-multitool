using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcAudioEventsThps3Export.Manifest))]
[JsonSerializable(typeof(GbcAudioEventsThps3Export.Events))]
internal sealed partial class GbcAudioEventsThps3JsonContext : JsonSerializerContext;

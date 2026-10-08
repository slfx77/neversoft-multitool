using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcAudioProgramCommand.Manifest))]
[JsonSerializable(typeof(GbcAudioProgramCommand.Events))]
internal sealed partial class GbcAudioProgramJsonContext : JsonSerializerContext;

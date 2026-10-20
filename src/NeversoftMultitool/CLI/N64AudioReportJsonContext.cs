using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>Closed catalog metadata for trimmed publication; generated code requires the partial declaration.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(N64AudioPendingReport))]
[JsonSerializable(typeof(N64AudioCompletedReport))]
internal sealed partial class N64AudioReportJsonContext : JsonSerializerContext
{
    /// <summary>Retains legacy enum spelling without the reflection-based enum converter factory.</summary>
    internal static N64AudioReportJsonContext CamelCase { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            new JsonStringEnumConverter<N64RomAudioEntryKind>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<N64RomAudioEntryStatus>(JsonNamingPolicy.CamelCase)
        }
    });
}

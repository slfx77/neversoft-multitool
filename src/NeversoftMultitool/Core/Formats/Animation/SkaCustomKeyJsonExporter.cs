using JetBrains.Annotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Writes a stable inspection sidecar for SKA custom events. Custom keys
///     are intentionally kept out of glTF animation channels because they are
///     engine actions rather than node TRS samples.
/// </summary>
internal static partial class SkaCustomKeyJsonExporter
{
    internal const string SchemaName = "neversoft.ska.customKeys";
    internal const int CurrentSchemaVersion = 1;

    internal static void Write(string outputPath, string sourceFile, SkaAnimation animation)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outputPath, Serialize(sourceFile, animation));
    }

    internal static string Serialize(string sourceFile, SkaAnimation animation)
    {
        var manifest = new CustomKeyManifest
        {
            Schema = SchemaName,
            SchemaVersion = CurrentSchemaVersion,
            Source = Path.GetFileName(sourceFile),
            DurationSeconds = animation.Duration,
            Keys = animation.CustomKeys.Select(ToManifestKey).ToArray()
        };

        return JsonSerializer.Serialize(manifest, SkaCustomKeyManifestJsonContext.Default.CustomKeyManifest);
    }

    private static CustomKeyManifestEntry ToManifestKey(SkaCustomKey key)
    {
        var typedPayload = key.Fov.HasValue || key.ScriptQbKey.HasValue;
        return new CustomKeyManifestEntry
        {
            Timestamp = key.Timestamp,
            Type = key.Type,
            Name = key.Name,
            Size = key.Size,
            Fov = key.Fov,
            ScriptQbKey = key.ScriptQbKey.HasValue ? $"0x{key.ScriptQbKey.Value:X8}" : null,
            ScriptName = key.ScriptQbKey.HasValue
                ? QbKey.QbKey.TryResolve(key.ScriptQbKey.Value)
                : null,
            PayloadHex = !typedPayload || key.Size != 16 ? Convert.ToHexString(key.Payload) : null
        };
    }

    /// <summary>Roots the complete inspection schema for trimmed CLI publication without reflection.</summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(CustomKeyManifest))]
    private sealed partial class SkaCustomKeyManifestJsonContext : JsonSerializerContext;

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class CustomKeyManifest
    {
        public required string Schema { get; init; }
        public required int SchemaVersion { get; init; }
        public required string Source { get; init; }
        public required float DurationSeconds { get; init; }
        public required CustomKeyManifestEntry[] Keys { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class CustomKeyManifestEntry
    {
        public required uint Timestamp { get; init; }
        public required uint Type { get; init; }
        public required string Name { get; init; }
        public required uint Size { get; init; }
        public float? Fov { get; init; }
        public string? ScriptQbKey { get; init; }
        public string? ScriptName { get; init; }
        public string? PayloadHex { get; init; }
    }
}

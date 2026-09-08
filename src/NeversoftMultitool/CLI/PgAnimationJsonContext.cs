using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PgAnimationManifest))]
[JsonSerializable(typeof(PgAnimationCommand.Options), TypeInfoPropertyName = "PgAnimationSelection")]
internal sealed partial class PgAnimationJsonContext : JsonSerializerContext;

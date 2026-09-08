using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PgSceneExportManifest))]
[JsonSerializable(typeof(PgSceneRenderPlan))]
internal sealed partial class PgSceneJsonContext : JsonSerializerContext;

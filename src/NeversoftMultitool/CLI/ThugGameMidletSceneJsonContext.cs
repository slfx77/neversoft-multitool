using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThugGameMidletSceneManifest))]
[JsonSerializable(typeof(ThugGameMidletSceneView))]
internal sealed partial class ThugGameMidletSceneJsonContext : JsonSerializerContext
{
}

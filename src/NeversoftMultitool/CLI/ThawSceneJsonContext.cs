using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThawSceneManifest))]
[JsonSerializable(typeof(ThawGraphFile))]
[JsonSerializable(typeof(ThawSceneAnimationFile))]
internal sealed partial class ThawSceneJsonContext : JsonSerializerContext
{
}

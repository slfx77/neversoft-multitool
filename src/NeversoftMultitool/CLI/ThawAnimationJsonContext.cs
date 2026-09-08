using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThawAnimationManifest))]
[JsonSerializable(typeof(ThawGraphFile))]
internal sealed partial class ThawAnimationJsonContext : JsonSerializerContext
{
}

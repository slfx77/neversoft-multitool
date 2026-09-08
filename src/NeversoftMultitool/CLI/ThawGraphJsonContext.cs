using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThawGraphMemberManifest))]
[JsonSerializable(typeof(ThawGraphBundleManifest))]
internal sealed partial class ThawGraphJsonContext : JsonSerializerContext
{
}

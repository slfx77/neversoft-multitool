using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8BodyManifest))]
[JsonSerializable(typeof(P8BodyData))]
internal sealed partial class P8BodyJsonContext : JsonSerializerContext;

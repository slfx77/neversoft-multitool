using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcThps1SpriteCatalog))]
internal sealed partial class GbcSpritesThps1JsonContext : JsonSerializerContext;

using System.Text.Json.Serialization;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcGenericSpritesCommand.Manifest))]
internal sealed partial class GbcGenericSpritesJsonContext : JsonSerializerContext;

// Keep each catalog's nested Frame/Source/Bounds types in a separate generated context.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(GbcGenericSpritesCommand.CatalogMetadata))]
internal sealed partial class GbcGenericThps2JsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps1GenericSpriteCatalog))]
internal sealed partial class GbcGenericEffectsJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps2Kind1WidgetCatalog))]
internal sealed partial class GbcGenericWidgetsJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps1Template2SpriteCatalog))]
internal sealed partial class GbcGenericTemplate2JsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(Core.Formats.Gbc.GbcThps2Kind1MenuCatalog))]
internal sealed partial class GbcGenericMenusJsonContext : JsonSerializerContext;

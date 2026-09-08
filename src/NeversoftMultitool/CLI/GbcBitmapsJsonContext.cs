using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcBitmapsCommand.Manifest))]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Map), TypeInfoPropertyName = "Thps2Map")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Map>), TypeInfoPropertyName = "Thps2Maps")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Screen), TypeInfoPropertyName = "Thps2Screen")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Screen>), TypeInfoPropertyName = "Thps2Screens")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Transfer), TypeInfoPropertyName = "Thps2Transfer")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.Transfer>), TypeInfoPropertyName = "Thps2Transfers")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.Palette), TypeInfoPropertyName = "Thps2Palette")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.SelectorContext), TypeInfoPropertyName = "Thps2SelectorContext")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.SelectorContext>),
    TypeInfoPropertyName = "Thps2SelectorContexts")]
[JsonSerializable(typeof(GbcThps2ScreenCatalog.SourceEvidence), TypeInfoPropertyName = "Thps2SourceEvidence")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2ScreenCatalog.SourceEvidence>),
    TypeInfoPropertyName = "Thps2SourceEvidenceList")]
[JsonSerializable(typeof(GbcThps2HighColorCatalog.Transfer), TypeInfoPropertyName = "HighColorTransfer")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2HighColorCatalog.Transfer>),
    TypeInfoPropertyName = "HighColorTransfers")]
[JsonSerializable(typeof(GbcThps2HighColorCatalog.SourceEvidence), TypeInfoPropertyName = "HighColorSourceEvidence")]
[JsonSerializable(typeof(IReadOnlyList<GbcThps2HighColorCatalog.SourceEvidence>),
    TypeInfoPropertyName = "HighColorSourceEvidenceList")]
internal sealed partial class GbcBitmapsJsonContext : JsonSerializerContext;

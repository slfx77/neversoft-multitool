using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GbcCollisionCommand.Inspection))]
[JsonSerializable(typeof(GbcCollisionCommand.VerticalInspection))]
[JsonSerializable(typeof(GbcThps3SpanPosition.Source), TypeInfoPropertyName = "SpanPositionSource")]
[JsonSerializable(typeof(GbcThps3SpanPosition.Result), TypeInfoPropertyName = "SpanPositionResult")]
internal sealed partial class GbcCollisionJsonContext : JsonSerializerContext;

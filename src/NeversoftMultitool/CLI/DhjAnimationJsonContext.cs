using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DhjAnimationManifest))]
[JsonSerializable(typeof(MascotCapsuleModel.Bone), TypeInfoPropertyName = "ModelBone")]
[JsonSerializable(typeof(MascotCapsuleModel.Bone[]), TypeInfoPropertyName = "ModelBones")]
[JsonSerializable(typeof(MascotCapsuleActionTable.Bone), TypeInfoPropertyName = "ActionBone")]
[JsonSerializable(typeof(MascotCapsuleActionTable.Bone[]), TypeInfoPropertyName = "ActionBones")]
internal sealed partial class DhjAnimationJsonContext : JsonSerializerContext;

using JetBrains.Annotations;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class BlendPackageManifest
{
    // Keep PascalCase DTO names and literal native dictionary keys for import_package.py.
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    internal static JsonTypeInfo<BlendPackageManifest> TypeInfo { get; } =
        (JsonTypeInfo<BlendPackageManifest>)JsonOptions.GetTypeInfo(typeof(BlendPackageManifest));

    private static JsonSerializerOptions CreateJsonOptions()
    {
        // Boxed native fields and manifest DTOs each supply their own generated contracts.
        var options = new JsonSerializerOptions(NeversoftBlendPackageJsonContext.Default.Options)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(
                NeversoftBlendPackageJsonContext.Default, NativeRenderMetadataJsonContext.Default)
        };
        options.MakeReadOnly();
        return options;
    }

    // Written into the Blender package by the JSON serializer.
    [UsedImplicitly(ImplicitUseKindFlags.Access)]
    public int PackageVersion { get; init; } = 1;
    public required string Name { get; init; }
    public required string SourceKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FrameParkOnOpen { get; init; }
    public required string BlendPath { get; init; }
    public required List<BlendTextureManifest> Textures { get; init; }
    public required List<BlendMaterialManifest> Materials { get; init; }
    public required List<BlendMeshManifest> Meshes { get; init; }
    public required List<BlendNodeManifest> Nodes { get; init; }
    public required List<BlendSkeletonManifest> Skeletons { get; init; }
    public required List<BlendPerspectiveCameraManifest> PerspectiveCameras { get; init; }
    public required List<BlendAnimationManifest> Animations { get; init; }
    public required List<BlendColourPulseChannelManifest> ColourPulseChannels { get; init; }
    public required List<Dictionary<string, object?>> NativeMetadata { get; init; }

    public static BlendPackageManifest FromDocument(
        ModelDocument document,
        string blendPath,
        List<BlendTextureManifest>? textures = null,
        List<BlendMeshManifest>? meshes = null,
        List<BlendNodeManifest>? nodes = null,
        List<BlendSkeletonManifest>? skeletons = null,
        List<BlendAnimationManifest>? animations = null,
        List<BlendColourPulseChannelManifest>? colourPulseChannels = null)
    {
        return new BlendPackageManifest
        {
            Name = document.Name,
            SourceKind = document.SourceKind.ToString(),
            FrameParkOnOpen = document.SourceKind == ModelSourceKind.RenderWareBsp ||
                document.NativeSource is PsxNativeSource { ThpsPsxLevel: not null }
                    or XbxSceneNativeSource { IsThawXenPark: true }
                    or XbxSceneNativeSource { IsP8Ps3Park: true } or XbxSceneNativeSource { IsP8XenPark: true }
                    or XbxSceneNativeSource { IsProvingGroundPs3Park: true }
                    or XbxSceneNativeSource { IsProvingGroundXenPark: true }
                    or DhjWiiCourseNativeSource,
            BlendPath = blendPath,
            Textures = textures ?? document.Textures.Select(static texture => new BlendTextureManifest
            {
                Name = texture.Name,
                PngPath = null,
                WrapU = texture.WrapU.ToString(),
                WrapV = texture.WrapV.ToString(),
                NearestFilter = texture.NearestFilter ? true : null,
                NativeChecksum = texture.NativeChecksum
            }).ToList(),
            Materials = document.Materials.Select(static material => new BlendMaterialManifest
            {
                Name = material.Name,
                BaseColor = ToArray(material.BaseColor),
                TextureIndex = material.TextureIndex,
                AlphaMode = material.AlphaMode.ToString(),
                AlphaCutoff = material.AlphaCutoff,
                DoubleSided = material.DoubleSided,
                Unlit = material.Unlit,
                NativeMetadata = material.NativeMetadata.Select(NativeRenderMetadataJson.ToDictionary).ToList()
            }).ToList(),
            Meshes = meshes ?? [],
            Nodes = nodes ?? [],
            Skeletons = skeletons ?? [],
            PerspectiveCameras = document.PerspectiveCameras
                .Where(camera => ModelPerspectiveCameraValidation.IsValid(document, camera))
                .Select(static camera => new BlendPerspectiveCameraManifest
                {
                    Name = camera.Name,
                    SkeletonIndex = camera.SkeletonIndex,
                    BoneIndex = camera.BoneIndex,
                    AspectRatio = camera.AspectRatio,
                    VerticalFieldOfViewRadians = camera.VerticalFieldOfViewRadians,
                    ZNear = camera.ZNear,
                    ZFar = camera.ZFar
                }).ToList(),
            Animations = animations ?? [],
            ColourPulseChannels = colourPulseChannels ?? [],
            NativeMetadata = document.NativeMetadata.Select(NativeRenderMetadataJson.ToDictionary).ToList()
        };
    }

    private static float[] ToArray(Vector4 value)
    {
        return [value.X, value.Y, value.Z, value.W];
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(BlendPackageManifest))]
internal sealed partial class NeversoftBlendPackageJsonContext : JsonSerializerContext;

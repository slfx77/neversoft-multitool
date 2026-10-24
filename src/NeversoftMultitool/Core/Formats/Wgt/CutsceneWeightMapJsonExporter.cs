using JetBrains.Annotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Wgt;

/// <summary>Writes deterministic schema-v1 inspection JSON for supported compiled WGT metadata.</summary>
public static partial class CutsceneWeightMapJsonExporter
{
    public const string SchemaName = "neversoft.wgt.meshScaling";
    public const int CurrentSchemaVersion = 1;


    public static void Write(
        string outputPath,
        string sourceFile,
        CutsceneWeightMapDocument document)
    {
        // Fully materialize the manifest before creating or truncating the destination.
        var json = Serialize(sourceFile, document);
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outputPath, json);
    }

    public static string Serialize(string sourceFile, CutsceneWeightMapDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.Vertices);

        if (document.Version is not (1 or 2))
        {
            throw new InvalidDataException(
                $"Unsupported WGT version {document.Version}; expected version 1, or version 2 on PS2");
        }

        if (document.Version == 2 && document.Platform != CutsceneWeightMapPlatform.Ps2)
        {
            throw new InvalidDataException("WGT version 2 is supported only for the PS2 layout");
        }

        var platform = document.Platform switch
        {
            CutsceneWeightMapPlatform.Ps2 => "ps2",
            CutsceneWeightMapPlatform.Xbox => "xbox",
            _ => throw new InvalidDataException($"Unsupported WGT platform {document.Platform}")
        };

        var vertices = new VertexManifest[document.Vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = document.Vertices[i]
                         ?? throw new InvalidDataException($"WGT document contains a null vertex at index {i}");
            if (!float.IsFinite(vertex.Weight0)
                || !float.IsFinite(vertex.Weight1)
                || !float.IsFinite(vertex.Weight2))
            {
                throw new InvalidDataException($"WGT vertex {i} contains a non-finite mesh-scaling weight");
            }

            if (document.Version == 2 && vertex.Version2UnknownLeadingRawWord is null)
            {
                throw new InvalidDataException(
                    $"WGT version 2 vertex {i} is missing its unknown leading raw word");
            }

            if (document.Version == 1 && vertex.Version2UnknownLeadingRawWord is not null)
            {
                throw new InvalidDataException(
                    $"WGT version 1 vertex {i} contains a version-2-only leading raw word");
            }

            vertices[i] = new VertexManifest
            {
                Weights = vertex.Weights,
                BoneIndices = vertex.BoneIndices,
                Version2UnknownLeadingRawWord = vertex.Version2UnknownLeadingRawWord is { } rawWord
                    ? ToHex(rawWord)
                    : null
            };
        }

        var manifest = new Manifest
        {
            Schema = SchemaName,
            SchemaVersion = CurrentSchemaVersion,
            Source = Path.GetFileName(sourceFile),
            Platform = platform,
            ByteOrder = "littleEndian",
            SerializedSize = document.SerializedSize,
            SerializedSha256 = document.SerializedSha256,
            FormatVersion = document.Version,
            VertexCount = vertices.Length,
            GeometryApplicationStatus = "notApplied",
            Vertices = vertices
        };

        return JsonSerializer.Serialize(manifest, WeightMapManifestJsonContext.Default.Manifest);
    }

    private static string ToHex(uint value)
    {
        return $"0x{value:X8}";
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class Manifest
    {
        public required string Schema { get; init; }
        public required int SchemaVersion { get; init; }
        public required string Source { get; init; }
        public required string Platform { get; init; }
        public required string ByteOrder { get; init; }
        public required int SerializedSize { get; init; }
        public required string SerializedSha256 { get; init; }
        public required uint FormatVersion { get; init; }
        public required int VertexCount { get; init; }
        public required string GeometryApplicationStatus { get; init; }
        public required VertexManifest[] Vertices { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class VertexManifest
    {
        public required float[] Weights { get; init; }
        public required sbyte[] BoneIndices { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Version2UnknownLeadingRawWord { get; init; }
    }
    /// <summary>Roots the complete exported JSON shape without reflection during trimmed CLI publication.</summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true,
        GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class WeightMapManifestJsonContext : JsonSerializerContext;

}

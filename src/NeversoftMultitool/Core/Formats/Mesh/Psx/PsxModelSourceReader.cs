// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Catalog;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Core.Models.Sources;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Inspects PlayStation v4 object banks and bounded HIER/0x2C characters with embedded indexed textures.</summary>
public sealed class PsxModelSourceReader : IModelSourceReader, IModelSourceFormatMetadataProvider
{
    /// <inheritdoc/>
    public string FormatId => "nmt.psx";

    /// <inheritdoc/>
    public bool SupportsInspectionWithoutPixelDecoding => true;

    /// <inheritdoc/>
    public ModelSourceFormatMetadata FormatMetadata { get; } = new("PlayStation PSX", ["Little-endian v4 static object and HIER/0x2C character banks"],
        SceneUnits.Unknown, "Uses the model and placement divisors of the original PlayStation reader. Physical scale is unknown.",
        [new("inspection", "Static v4 triangle and quad packets",
            "Inspects placements, packet colors, UVs and embedded 4-bit or 8-bit indexed images."),
         new("character", "V4 character hierarchy and animation slots",
            "Inspects joints, stitched geometry, draw packets and compressed animation slot declarations. Native animation channels and runtime lighting require preparation.")]);

    /// <inheritdoc/>
    public ModelProbeResult Probe(ModelSourceCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var bytes = candidate.Content;
        if (bytes.Length < 12) return ModelProbeResult.NotAModel;
        var header = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (header is not (0x00020003 or 0x00020004 or 0x00020006)) return ModelProbeResult.NotAModel;

        var objects = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if (objects == 0) return ModelProbeResult.NotAModel;
        var metadata = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        var directoryEnd = 12L + 36L * objects + 4;
        long? length = candidate.IsComplete ? bytes.Length : candidate.Length;
        if (metadata < directoryEnd || (length.HasValue && metadata >= length))
            return ModelProbeResult.NotAModel;
        var evidence = new ModelProbeEvidence(0, 12, "Packed PSX version, model signature, metadata pointer and object count.");
        if (header != 0x00020004)
            return Unsupported("This PSX mesh revision is outside the little-endian v4 inspection profiles.");
        if (objects > PsxStaticBankLayout.MaximumObjects)
            return Unsupported("PSX object count exceeds the static inspection limit.");
        if (length > PsxStaticBankLayout.MaximumSourceBytes)
            return Unsupported("Static PSX inspection supports banks up to 1 MiB.");
        // A large bank is probed by prefix. State exactly what the original table declares,
        // independently of how many clips the normalized document can evaluate.
        if (metadata + 12L <= bytes.Length &&
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[(int)metadata..]) == PsxMeshFile.HierChunkV2Tag)
        {
            var slots = BinaryPrimitives.ReadUInt32LittleEndian(bytes[((int)metadata + 8)..]);
            evidence = new ModelProbeEvidence((int)metadata, 12,
                FormattableString.Invariant($"The v4 0x2C header declares {slots} native animation slots. Normalized animation counts exclude compressed slots."));
        }
        if (!candidate.IsComplete)
            return new ModelProbeResult(ModelProbeKind.Supported, ModelProbeConfidence.Tentative, evidence);
        try
        {
            PsxStaticBankLayout.Read(bytes, CancellationToken.None);
            return new ModelProbeResult(ModelProbeKind.Supported, ModelProbeConfidence.Confirmed, evidence);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException) { return Unsupported(e.Message); }

        ModelProbeResult Unsupported(string reason) =>
            new(ModelProbeKind.Unsupported, ModelProbeConfidence.Tentative, evidence, reason);
    }

    /// <inheritdoc/>
    public ModelReadResult Read(ModelSourceItem item, ModelReadContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (item.Reference != context.Item.Reference || !ReferenceEquals(item.Source, context.Item.Source))
            throw new ArgumentException("The PSX reader requires the context's exact source occurrence.", nameof(item));
        if (context.Purpose != ModelReadPurpose.Inspection)
            throw new NotSupportedException("The v4 PSX source reader supports inspection of object and character banks.");
        if (item.Length > PsxStaticBankLayout.MaximumSourceBytes)
            throw new NotSupportedException("Static PSX inspection supports banks up to 1 MiB.");
        var bytes = SourceFileRead.ReadToEndBytes(context.Input, PsxStaticBankLayout.MaximumSourceBytes, cancellationToken);
        if (item.Length is { } length && length != bytes.LongLength)
            throw new InvalidDataException("The PSX length differs from its source entry.");
        var layout = PsxStaticBankLayout.Read(bytes, cancellationToken);
        var file = PsxMeshFile.Parse(bytes, bakeColourPulses: false)
            ?? throw new InvalidDataException("The PSX parser could not read the validated mesh bank.");
        var full = context.NativeDetail == ModelNativeDetail.Full;
        var doc = PsxStaticBankDocument.Map(file, layout, bytes, item.Reference, full, cancellationToken);
        return new ModelReadResult(doc, Coverage(file, layout, item, full, cancellationToken));
    }

    /// <summary>Disjoint file ranges bound parsed records, split vertex buffers, owned copies and inspection tables.</summary>
    internal static ModelMemoryEstimate EstimateMemory(ModelInputItem input)
    {
        var source = Math.Min(input.Source.Length ?? PsxStaticBankLayout.MaximumSourceBytes, PsxStaticBankLayout.MaximumSourceBytes);
        return new ModelMemoryEstimate(source, 512 * source + 128 * 1024,
            "Disjoint source extents bound packet vertices, material runs and native streams. Indexed images retain their original bytes without an expanded pixel buffer.");
    }

    private static ModelSourceCoverage Coverage(PsxMeshFile file, PsxStaticBankLayout layout,
        ModelSourceItem item, bool full, CancellationToken token)
    {
        var elements = new List<ModelSourceElement>();
        var classes = new List<ModelSourceClassification>();
        var textures = layout.Textures;
        var evidence = "Original v4 object table, mesh blocks and face packets.";
        Add("header", "psx.file-header", ModelSourceCoverageKind.NativeOnly, "The document retains the native revision, counts and coordinate divisors.");
        Add("layout", "psx.file-layout", full ? ModelSourceCoverageKind.NativeOnly : ModelSourceCoverageKind.Dropped,
            full ? "The complete original file is retained." : "Full native detail retains the complete original file, including unused words and padding.");
        if (file.GouraudPalette is not null) Add("RGBs", "psx.palette");
        if (layout.Character is { } character)
        {
            evidence += FormattableString.Invariant($" HIER declares {file.Objects.Count} joints. The 0x2C bank declares {character.SlotCount} native animation slots. The normalized animation count excludes these compressed slots.");
            Add("HIER", "psx.hierarchy");
            for (var slot = 0; slot < character.SlotCount; slot++)
                Add($"0x2C:{slot}", "psx.animation-slot", ModelSourceCoverageKind.NativeOnly,
                    "Native slot offset, frame count and tween flag. Full native detail retains the compressed bank.");
        }
        for (var i = 0; i < textures.Palettes.Count; i++) Add($"clut:{i}", "psx.clut");
        for (var i = 0; i < textures.Images.Count; i++) Add($"image:{i}", "psx.indexed-image");
        for (var i = 0; i < file.Objects.Count; i++) Add($"object:{i}", "psx.object");
        for (var i = 0; i < file.Meshes.Count; i++)
        {
            Add($"mesh:{i}", "psx.mesh");
            Add($"mesh:{i}:points", "psx.vertices");
            Add($"mesh:{i}:normals", "psx.normals", full ? ModelSourceCoverageKind.NativeOnly : ModelSourceCoverageKind.Dropped,
                "Referenced directions are present on the geometry. Full native detail also retains unused directions and padding in original table order.");
            Add($"mesh:{i}:packets", "psx.face-packets");
        }
        return new ModelSourceCoverage(item.Reference, evidence, elements, classes, token);

        void Add(string id, string kind, ModelSourceCoverageKind coverage = ModelSourceCoverageKind.Typed, string? reason = null)
        {
            token.ThrowIfCancellationRequested();
            elements.Add(new ModelSourceElement(id, kind));
            classes.Add(new ModelSourceClassification(id, coverage, reason));
        }
    }
}

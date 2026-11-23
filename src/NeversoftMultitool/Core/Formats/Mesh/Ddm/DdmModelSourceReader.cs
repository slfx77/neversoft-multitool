// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Catalog;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Core.Models.Sources;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Inspects an original Xbox DDM object bank and the named textures in its sibling DDX.</summary>
public sealed class DdmModelSourceReader : IModelSourceReader, IModelSourceFormatMetadataProvider
{
    internal const int MaximumSourceBytes = SceneNativeState.MaximumRawBytes;

    /// <inheritdoc/>
    public string FormatId => "nmt.ddm";

    /// <inheritdoc/>
    public bool SupportsInspectionWithoutPixelDecoding => true;

    /// <inheritdoc/>
    public ModelSourceFormatMetadata FormatMetadata { get; } = new("Xbox DDM", ["Version 1 object banks"],
        SceneUnits.Unknown, "Coordinates retain their authored object-local units. Physical scale is unknown.",
        [
            new("inspection", "Original version-1 DDM up to 64 MiB",
                "Inspects object geometry, draw strips and authored materials. Conversion and preview use the application's existing paths."),
            new("textures", "The material names a texture",
                "Inspects stored DDS data from the same-stem sibling DDX without decoding pixels. Unresolved names remain visible."),
            new("placement", "The DDM belongs to a placed level",
                "Inspects the object bank. PSX placement, draw state and game-specific texture overrides require companion interpretation.")
        ]);

    /// <inheritdoc/>
    public ModelProbeResult Probe(ModelSourceCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var bytes = candidate.Content;
        if (bytes.Length < DdmFile.FileHeaderSize || DdmSourceDirectory.UInt32(bytes, 0) != 1)
            return ModelProbeResult.NotAModel;
        var declared = DdmSourceDirectory.UInt32(bytes, 4);
        long? length = candidate.IsComplete ? bytes.Length : candidate.Length;
        var objects = DdmSourceDirectory.UInt32(bytes, 8);
        if (objects == 0)
        {
            if (declared != DdmFile.FileHeaderSize || length != declared) return ModelProbeResult.NotAModel;
            return new ModelProbeResult(ModelProbeKind.Supported, ModelProbeConfidence.Tentative,
                new ModelProbeEvidence(0, DdmFile.FileHeaderSize, "Version-1 empty object table and complete 12-byte DDM extent."));
        }
        const int firstEntryEnd = DdmFile.FileHeaderSize + DdmFile.ObjectTableEntrySize;
        if (bytes.Length < firstEntryEnd) return ModelProbeResult.NotAModel;
        var tableEnd = DdmFile.FileHeaderSize + (long)objects * DdmFile.ObjectTableEntrySize;
        var first = DdmSourceDirectory.UInt32(bytes, DdmFile.FileHeaderSize);
        var size = DdmSourceDirectory.UInt32(bytes, DdmFile.FileHeaderSize + 4);
        if (first < tableEnd || size < DdmFile.ObjectHeaderSize || (long)first + size > (length ?? declared))
            return ModelProbeResult.NotAModel;
        var evidenceEnd = firstEntryEnd;
        var confidence = ModelProbeConfidence.Tentative;
        if ((long)first + DdmFile.ObjectHeaderSize <= bytes.Length)
        {
            var header = bytes[(int)first..];
            var required = DdmFile.SplitTableOffset(DdmSourceDirectory.UInt32(header, 120),
                DdmSourceDirectory.UInt32(header, 124), DdmSourceDirectory.UInt32(header, 128)) +
                (long)DdmSourceDirectory.UInt32(header, 132) * DdmFile.SplitSize;
            if (required > size) return ModelProbeResult.NotAModel;
            evidenceEnd = (int)first + DdmFile.ObjectHeaderSize;
            confidence = ModelProbeConfidence.Confirmed;
        }
        else if (length.HasValue && length != declared) return ModelProbeResult.NotAModel;

        var evidence = new ModelProbeEvidence(0, evidenceEnd, "Version-1 DDM directory and bounded original object span.");
        if (length > MaximumSourceBytes || objects > ModelSourceCoverage.MaximumElements - 2)
            return new ModelProbeResult(ModelProbeKind.Unsupported, confidence, evidence, "DDM exceeds the supported inspection limits.");
        return new ModelProbeResult(ModelProbeKind.Supported, confidence, evidence);
    }

    /// <inheritdoc/>
    public ModelReadResult Read(ModelSourceItem item, ModelReadContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (item.Reference != context.Item.Reference || !ReferenceEquals(item.Source, context.Item.Source))
            throw new ArgumentException("The DDM reader requires the context's exact source occurrence.", nameof(item));
        if (context.Purpose != ModelReadPurpose.Inspection)
            throw new NotSupportedException("The DDM source reader supports inspection of the original object bank.");
        if (item.Length > MaximumSourceBytes)
            throw new NotSupportedException("The DDM exceeds the 64 MiB inspection limit.");
        var bytes = SourceFileRead.ReadToEndBytes(context.Input, MaximumSourceBytes, cancellationToken);
        if (item.Length is { } expected && bytes.LongLength != expected)
            throw new InvalidDataException("The DDM length differs from its source entry.");

        var directory = DdmSourceDirectory.Read(bytes, cancellationToken);
        var model = DdmFile.Parse(bytes, cancellationToken);
        var identity = item.Reference.ToString();
        var full = context.NativeDetail == ModelNativeDetail.Full;
        ReadOnlyMemory<byte>? original = full ? new ReadOnlyMemory<byte>(bytes) : (ReadOnlyMemory<byte>?)null;
        var header = FormattableString.Invariant(
            $$"""{"version":1,"declaredDataSize":{{model.DeclaredDataSize}},"objectCount":{{model.Objects.Count}},"byteLength":{{bytes.Length}}}""");
        var sourceLayout = new SceneNativeState(new SceneElementRef(SceneElementKind.Document), "nmt.ddm.file", 1, header,
            new SceneSourceLocation(identity, "layout", 0, bytes.Length, item.Reference), original);
        var textures = DdmInspectionCompanion.Read(context, model, cancellationToken);
        var document = DdmModelDocumentMapper.Map(model, Path.GetFileNameWithoutExtension(item.Reference.Path),
            identity, sourceLayout, textures, cancellationToken);
        return new ModelReadResult(document, directory.Coverage(item.Reference, document, full, cancellationToken));
    }

    /// <summary>Reserves source bytes, expanded draw buffers, a forward-only companion and the source census.</summary>
    internal static ModelMemoryEstimate EstimateMemory(ModelInputItem input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var source = Math.Min(input.Source.Length ?? MaximumSourceBytes, MaximumSourceBytes);
        var objectPayload = Math.Max(0, source - DdmFile.FileHeaderSize - DdmFile.ObjectTableEntrySize - DdmFile.ObjectHeaderSize);
        var directory = DdmSourceDirectory.EstimateWorkingBytes(source, objectPayload);
        // DDX catalog inspection retains only the first matching entry for each name authored by the DDM.
        // Budget each possible material for its TOC name, descriptor and up to 31 mip declarations.
        var objectsWithMaterials = Math.Max(0, source - DdmFile.FileHeaderSize - DdmFile.ObjectHeaderSize - DdmFile.MaterialSize) /
            DdmFile.ObjectTableEntrySize;
        var materials = Math.Min(ModelSourceCoverage.MaximumElements, objectsWithMaterials * (objectPayload / DdmFile.MaterialSize));
        var ddx = materials == 0 ? 0 : materials * 4096 + 128 * 1024;
        if (ddx != 0 && input.Source.Source is not FolderAssetSource)
            ddx += 2L * DdmInspectionCompanion.MaximumSequentialBytes;
        return new ModelMemoryEstimate(source, directory + ddx,
            "8× admitted DDM bytes (up to 64 MiB), plus geometry and census bounded by the original length. " +
            "A matched DDX reserves 4 KiB per possible material descriptor plus 128 KiB scratch. Potentially forward-only sources also reserve two 64 MiB buffers.");
    }
}

// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Obtains the inspection census and bounds repeated geometry from the original DDM directory.</summary>
internal sealed class DdmSourceDirectory
{
    internal const long MaximumProjectionBytes = ModelDocument.MaximumNativePayloadBytes;
    private readonly ObjectCounts[] _objects;

    private DdmSourceDirectory(ObjectCounts[] objects) => _objects = objects;

    /// <summary>Bounds aliasing and split fan-out from the known file length before the directory is available.</summary>
    internal static long EstimateWorkingBytes(long sourceBytes, long objectPayload)
    {
        var objects = Math.Min(ModelSourceCoverage.MaximumElements,
            Math.Max(0, sourceBytes - DdmFile.FileHeaderSize - DdmFile.ObjectHeaderSize) / DdmFile.ObjectTableEntrySize);
        // I two-byte indices and S six-byte splits must fit the same payload. Even if every split
        // reuses every index, I*S cannot exceed payload² / (4*2*6). Directory entries may also alias.
        var references = objectPayload * objectPayload / (4 * DdmFile.IndexSize * DdmFile.SplitSize);
        var perObject = Math.Min(MaximumProjectionBytes, objectPayload / DdmFile.VertexSize * 64 + references * 96);
        var geometry = Math.Min(MaximumProjectionBytes, objects * perObject);
        var parsed = Math.Min(DdmModelSourceReader.MaximumSourceBytes, objects * (DdmFile.ObjectHeaderSize + objectPayload));
        var rows = Math.Min(ModelSourceCoverage.MaximumElements, 2 + objects * (3 + objectPayload / DdmFile.SplitSize));
        return 2 * geometry + parsed + 1024 * rows;
    }

    /// <summary>Validates directory spans and record counts before the parser allocates any object payload.</summary>
    internal static DdmSourceDirectory Read(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        if (bytes.Length < DdmFile.FileHeaderSize || UInt32(bytes, 0) != 1)
            throw new InvalidDataException("Expected a version-1 Xbox DDM header.");
        var count = UInt32(bytes, 8);
        var endOfTable = DdmFile.FileHeaderSize + (long)count * DdmFile.ObjectTableEntrySize;
        if (endOfTable > bytes.Length)
            throw new InvalidDataException("The DDM object table extends beyond the input.");
        if (count > ModelSourceCoverage.MaximumElements - 2)
            throw new NotSupportedException("The DDM object count exceeds the inspection census limit.");

        var objects = new ObjectCounts[count];
        long slots = 2 + count, expandedSource = 0, projectedBytes = 0;
        for (var index = 0; index < objects.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = DdmFile.FileHeaderSize + index * DdmFile.ObjectTableEntrySize;
            var start = UInt32(bytes, entry);
            var size = UInt32(bytes, entry + 4);
            if (start < endOfTable || size < DdmFile.ObjectHeaderSize || (long)start + size > bytes.Length)
                throw new InvalidDataException($"DDM object {index} has an invalid table span.");
            var header = bytes.Slice((int)start, (int)size);
            var materials = UInt32(header, 120);
            var vertices = UInt32(header, 124);
            var indices = UInt32(header, 128);
            var splits = UInt32(header, 132);
            var firstSplit = DdmFile.SplitTableOffset(materials, vertices, indices);
            var recordBytes = firstSplit + (long)splits * DdmFile.SplitSize;
            if (recordBytes > size)
                throw new InvalidDataException($"DDM object {index} declares records outside its own span.");
            slots += materials + (long)splits + (vertices > 0 ? 1 : 0) + (indices > 0 ? 1 : 0);
            if (slots > ModelSourceCoverage.MaximumElements)
                throw new NotSupportedException("The DDM record counts exceed the inspection census limit.");
            // Aliased directory entries and overlapping draws can perform much more work than the file size implies.
            expandedSource += recordBytes;
            if (expandedSource > DdmModelSourceReader.MaximumSourceBytes)
                throw new NotSupportedException("The cumulative DDM object payload exceeds the inspection limit.");
            projectedBytes += (long)vertices * 64;
            for (var split = 0; split < splits; split++)
            {
                if ((split & 1023) == 0) token.ThrowIfCancellationRequested();
                var splitBytes = header[((int)firstSplit + split * DdmFile.SplitSize)..];
                var firstIndex = BinaryPrimitives.ReadUInt16LittleEndian(splitBytes[2..]);
                var references = BinaryPrimitives.ReadUInt16LittleEndian(splitBytes[4..]);
                if (firstIndex + references > indices)
                    throw new InvalidDataException($"DDM object {index} split {split} exceeds its index table.");
                // At most one vertex, a remap entry and three expanded triangle indices per reference.
                projectedBytes += references * 96L;
            }
            if (projectedBytes > MaximumProjectionBytes)
                throw new NotSupportedException("The DDM draw ranges exceed the inspection geometry budget.");
            objects[index] = new((int)materials, (int)vertices, (int)indices, (int)splits);
        }
        return new DdmSourceDirectory(objects);
    }

    /// <summary>Classifies original table entries regardless of whether a split generated any drawable triangles.</summary>
    internal ModelSourceCoverage Coverage(AssetReference reference, ModelDocument document, bool full, CancellationToken token)
    {
        var elements = new List<ModelSourceElement>();
        var classifications = new List<ModelSourceClassification>();
        var rawCoverage = full ? ModelSourceCoverageKind.NativeOnly : ModelSourceCoverageKind.Dropped;
        Add("header", "ddm.file-header", ModelSourceCoverageKind.NativeOnly, "Original version, data size and object count.");
        Add("layout", "ddm.file-layout", rawCoverage, full ? "The complete original file is retained." :
            "Packed layout, padding and unused bytes require Full native detail.");
        for (var index = 0; index < _objects.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var obj = _objects[index];
            var id = $"object:{index}";
            Add(id, "ddm.object", ModelSourceCoverageKind.Typed);
            if (obj.Vertices > 0)
            {
                if (document.Nodes[index].MeshIndex.HasValue) Add($"{id}:vertices", "ddm.vertices", ModelSourceCoverageKind.Typed);
                else Add($"{id}:vertices", "ddm.vertices", rawCoverage, full ?
                    "The nondrawing vertex pool is retained in the original bytes." : "The object has no triangles to carry its original vertices.");
            }
            if (obj.Indices > 0)
                Add($"{id}:indices", "ddm.indices", rawCoverage, full ? "Original strip words are retained alongside the triangle projection." :
                    "Drawable strip faces are projected to triangles. Original strip words require Full native detail.");
            for (var m = 0; m < obj.Materials; m++)
                Add($"{id}:material:{m}", "ddm.material", ModelSourceCoverageKind.Typed,
                    "Indexed material and original surface metadata. PSX draw state is unresolved.");
            for (var s = 0; s < obj.Splits; s++)
                Add($"{id}:split:{s}", "ddm.split", ModelSourceCoverageKind.NativeOnly,
                    "Original strip range and material ordinal are retained as source metadata.");
        }
        return new ModelSourceCoverage(reference, "Original Xbox DDM object directory and its material, vertex, index and split counts.",
            elements, classifications, token);

        void Add(string id, string kind, ModelSourceCoverageKind disposition, string? reason = null)
        {
            token.ThrowIfCancellationRequested();
            elements.Add(new ModelSourceElement(id, kind));
            classifications.Add(new ModelSourceClassification(id, disposition, reason));
        }
    }

    internal static uint UInt32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private readonly record struct ObjectCounts(int Materials, int Vertices, int Indices, int Splits);
}

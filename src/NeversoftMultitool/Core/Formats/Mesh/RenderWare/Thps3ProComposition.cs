namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Maps a drawn geometry and its triangle slots back to the input clump. Input zero is the base.</summary>
internal sealed record Thps3ProGeometryOrigin(int InputIndex, int SourceAtomicIndex, int SourceGeometryIndex,
    IReadOnlyList<int> SourceTriangleSlots, IReadOnlyList<int> DisabledTriangleSlots);

/// <summary>A draw-ready clump and the original owners of its geometry-local materials and skin data.</summary>
internal sealed record Thps3ProComposedModel(RwDffClump Clump, IReadOnlyList<Thps3ProGeometryOrigin> GeometryOrigins,
    ReadOnlyMemory<uint> BoneHashes);

/// <summary>Applies selected THPS3 PS2 skinned parts in the order supplied by the appearance.</summary>
internal static class Thps3ProComposition
{
    /// <summary>The retail loader prepends atomics as it reads, masks the existing clump, then prepends the transferred part atomics.</summary>
    internal static Thps3ProComposedModel Compose(RwDffClump baseModel, IReadOnlyList<RwDffClump> orderedParts,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var baseAtomics = ReadSkinned(baseModel, 0, token);
        var palette = baseAtomics[0];
        var frame = palette.Atomic.FrameIndex;
        var drawOrder = new LinkedList<Piece>();
        foreach (var piece in baseAtomics)
        {
            if (piece.Atomic.FrameIndex != frame || baseModel.Frames[frame].ParentIndex != -1)
            {
                throw new InvalidDataException("The base skinned atomics must identify the same root attachment frame.");
            }
            CheckPalette(palette, piece);
            drawOrder.AddFirst(piece);
        }

        for (var index = 0; index < orderedParts.Count; index++)
        {
            var incoming = ReadSkinned(orderedParts[index], index + 1, token);
            // The iterator stops on the first skinned atomic in runtime order (last serialized).
            var mask = incoming[^1].Metadata.IncomingMask;
            foreach (var existing in drawOrder)
            {
                token.ThrowIfCancellationRequested();
                existing.HiddenBy |= mask;
            }
            for (var atomicIndex = incoming.Count - 1; atomicIndex >= 0; atomicIndex--)
            {
                var piece = incoming[atomicIndex];
                CheckPalette(palette, piece);
                drawOrder.AddFirst(piece);
            }
        }

        var geometries = new RwGeometry[drawOrder.Count];
        var atomics = new RwAtomic[geometries.Length];
        var origins = new Thps3ProGeometryOrigin[geometries.Length];
        var output = 0;
        foreach (var piece in drawOrder)
        {
            token.ThrowIfCancellationRequested();
            geometries[output] = Thps3ProDrawGeometry.Prepare(piece.Geometry, piece.Metadata, piece.HiddenBy,
                piece.Label, token, out var slots, out var disabled);
            origins[output] = new(piece.InputIndex, piece.AtomicIndex, piece.Atomic.GeometryIndex, slots, disabled);
            atomics[output] = new RwAtomic
            {
                FrameIndex = frame, GeometryIndex = output, Flags = piece.Atomic.Flags, SkinData = piece.Skin
            };
            output++;
        }
        return new(new RwDffClump
        {
            Frames = baseModel.Frames, Geometries = geometries, Atomics = atomics,
            SourceLibraryId = baseModel.SourceLibraryId, FreshPs2Metadata = baseModel.FreshPs2Metadata,
            BaseHierarchySkin = palette.Skin, NativePreviewUnsupportedReason = null
        }, origins, palette.Metadata.BoneHashes);
    }

    private static List<Piece> ReadSkinned(RwDffClump clump, int inputIndex, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (clump.SourceLibraryId != 0x310 || clump.NativePreviewUnsupportedReason is not null)
        {
            throw new InvalidDataException($"Outfit input {inputIndex} requires a supported THPS3 PS2 clump. " +
                (clump.NativePreviewUnsupportedReason ?? $"Unexpected library ID {clump.SourceLibraryId:X}."));
        }
        var pieces = new List<Piece>();
        for (var index = 0; index < clump.Atomics.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var atomic = clump.Atomics[index];
            if (atomic.SkinData is not { } skin)
            {
                // The transfer callback skips unskinned incoming atomics. An unskinned base
                // would stay in the original clump, which this skinned model cannot represent.
                if (inputIndex == 0)
                {
                    throw new InvalidDataException($"Base atomic {index} is unskinned.");
                }
                continue;
            }
            if ((uint)atomic.FrameIndex >= (uint)clump.Frames.Length ||
                (uint)atomic.GeometryIndex >= (uint)clump.Geometries.Length)
            {
                throw new InvalidDataException($"Outfit input {inputIndex} atomic {index} has an unresolved frame or geometry.");
            }
            var geometry = clump.Geometries[atomic.GeometryIndex];
            if (geometry.NeversoftGeometry is not { } metadata ||
                (!metadata.TriangleMasks.IsEmpty && metadata.TriangleMasks.Length != geometry.Triangles.Length))
            {
                throw new InvalidDataException($"Outfit input {inputIndex} atomic {index} has missing AF02 data or ambiguous triangle mask slots.");
            }
            if (skin.NumBones is < 1 or > 256 || metadata.BoneHashes.Length != skin.NumBones ||
                skin.Bones.Length != skin.NumBones || skin.NumVertices != geometry.Vertices.Length ||
                skin.BoneIndices.LongLength != 4L * skin.NumVertices || skin.BoneWeights.LongLength != 4L * skin.NumVertices)
            {
                throw new InvalidDataException($"Outfit input {inputIndex} atomic {index} has an incomplete rig or vertex skin.");
            }
            pieces.Add(new(inputIndex, index, atomic, skin, geometry, metadata));
        }
        if (pieces.Count == 0)
        {
            throw new InvalidDataException($"Outfit input {inputIndex} contains no skinned atomics.");
        }
        return pieces;
    }

    private static void CheckPalette(Piece target, Piece piece)
    {
        if (!target.Metadata.BoneHashes.Span.SequenceEqual(piece.Metadata.BoneHashes.Span))
        {
            throw new InvalidDataException($"{piece.Label} does not match the base rig's ordered bone hashes.");
        }
        for (var slot = 0; slot < target.Skin.Bones.Length; slot++)
        {
            var expected = target.Skin.Bones[slot];
            var actual = piece.Skin.Bones[slot];
            if (actual.Id != expected.Id || actual.Index != expected.Index || actual.Flags != expected.Flags)
            {
                throw new InvalidDataException($"{piece.Label} does not match the base rig at bone slot {slot}.");
            }
            // The game attaches the actor's hierarchy to each skin. The inverse matrix still belongs to the atomic.
            if (!RwSkinBindMatrix.IsUsable(actual.InverseBindMatrix))
            {
                throw new InvalidDataException($"{piece.Label} has an invalid inverse bind matrix at bone slot {slot}.");
            }
        }
    }

    private sealed record Piece(int InputIndex, int AtomicIndex, RwAtomic Atomic, RwSkinData Skin,
        RwGeometry Geometry, RwNeversoftGeometryData Metadata)
    {
        internal uint HiddenBy { get; set; }
        internal string Label => $"Outfit input {InputIndex} atomic {AtomicIndex}";
    }
}

using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     THAW worldzone object-MDL node trees: recursive CGeomNode walk with
///     per-node leaf extraction.
/// </summary>
internal static class Ps2ObjectMdlParser
{
    /// <summary>Where a node has the number of the model part it belongs to. It is -1 for a node that belongs to its parent's part.</summary>
    private const int PartOffset = 0x41;

    /// <summary>
    ///     Object-MDL path (THAW worldzone object MDLs — cars etc., 0x9BCC234D). These have
    ///     explicit bone sections and few preamble records; the scanner + ScanBatchForCenter
    ///     combo has historically worked for them.
    /// </summary>
    internal static Ps2GeomScene ParseObjectMdl(
        byte[] data,
        Ps2MdlPreamble.Preamble? preamble,
        IReadOnlyList<Ps2MdlPreamble.MdlBone>? bones,
        int vifStart,
        string? diagnosticsName,
        Action<Ps2GeomLeafRejection>? rejectionLogger)
    {
        var leaves = new List<Ps2GeomLeaf>();
        var currentGsCtx = new Ps2GeomGsContext();
        var currentCenter = Vector3.Zero;
        var hasGsContext = false;

        var batchRanges = Ps2GeomMdlBatchScanner.FindProvenCompactDmaChainBatchRanges(data, vifStart);
        if (batchRanges.Count == 0)
        {
            batchRanges = Ps2GeomMdlBatchScanner.FindMscalBatchRanges(data, vifStart, data.Length);
            var signatureBatchRanges =
                Ps2GeomMdlBatchScanner.FindRepeatedBatchSignatureRanges(data, vifStart, data.Length);
            if (signatureBatchRanges.Count >= 8 && signatureBatchRanges.Count > batchRanges.Count)
            {
                batchRanges = signatureBatchRanges;
            }
        }

        var placements = Ps2MdlPlacementResolver.ResolveObjectPlacements(preamble, batchRanges);
        var unit = preamble is not null && Ps2LevelMdlParser.TryFindLeaves(data, preamble, out var meshes, out var streams)
            ? Ps2MdlUnit.Read(data, meshes, streams)
            : Ps2MdlUnit.Inches;

        for (var batchIndex = 0; batchIndex < batchRanges.Count; batchIndex++)
        {
            var (batchStart, batchEnd) = batchRanges[batchIndex];
            currentGsCtx.DrawPrimTemplate = null;
            currentGsCtx.DepthTag = null;
            currentGsCtx.DrawSingleSided = null;
            currentGsCtx.InvalidatesPrim = false;
            var gsCtx = Ps2GeomMdlBatchScanner.ScanBatchForGsContext(data, batchStart, batchEnd);
            var center = Ps2GeomMdlBatchScanner.ScanBatchForCenter(data, batchStart, batchEnd);

            if (gsCtx is { HasRegisters: true } scan)
            {
                currentGsCtx = scan.MergeWith(currentGsCtx);
                hasGsContext = true;
                // New source-only observations must not change the legacy center-reset rule.
                if ((scan.Present & Ps2GeomGsSource.LegacyRegisters) != 0)
                {
                    currentCenter = center ?? Vector3.Zero;
                }
                else if (center.HasValue)
                {
                    currentCenter = center.Value;
                }
            }
            else if (center.HasValue)
            {
                currentCenter = center.Value;
            }

            var batchVerts = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(data, batchStart, batchEnd,
                currentCenter, out var batchStarts, unit.Step);
            if (placements.TryGetValue(batchIndex, out var placement))
            {
                batchVerts = Ps2MdlPlacementResolver.ApplyPlacement(batchVerts, placement);
            }

            if (batchVerts.Length == 0)
            {
                rejectionLogger?.Invoke(Ps2GeomFile.MakeRejection(
                    diagnosticsName, "parse", "empty_batch", batchIndex, batchVerts, currentGsCtx.Tex0));
                continue;
            }

            if (Ps2GeomFile.ShouldSkipWorldZoneBatch(batchVerts))
            {
                rejectionLogger?.Invoke(Ps2GeomFile.MakeRejection(
                    diagnosticsName, "parse", "huge_origin_helper_batch", batchIndex, batchVerts, currentGsCtx.Tex0));
                continue;
            }

            leaves.Add(
                Ps2GeomFile.MakeLeafFromMdlMesh(batchVerts, hasGsContext ? currentGsCtx : new Ps2GeomGsContext(),
                    sourceBatchStarts: batchStarts));
        }

        return new Ps2GeomScene
        {
            Leaves = leaves,
            MdlPreamble = preamble,
            Bones = bones,
            Inch = unit.Inch
        };
    }

    internal static void WalkNodeTree(byte[] data, int baseOffset, int rootNodeOffset, List<Ps2GeomLeaf> leaves,
        Ps2ModelParts? parts = null, float step = Ps2MdlUnit.InchStep)
    {
        var stack = new Stack<(int Offset, uint SceneObject, int Part)>();
        var visited = new HashSet<int>();
        stack.Push((rootNodeOffset, 0, -1));

        while (stack.Count > 0)
        {
            var (nodeOffset, owner, ownerPart) = stack.Pop();
            if (nodeOffset == -1 || !visited.Add(nodeOffset))
            {
                continue;
            }

            var abs64 = (long)baseOffset + nodeOffset;
            if (abs64 < 0 || abs64 > data.Length - 80L)
            {
                continue;
            }

            var abs = (int)abs64;

            var span = data.AsSpan(abs);
            var sphereX = BinaryPrimitives.ReadSingleLittleEndian(span);
            var sphereY = BinaryPrimitives.ReadSingleLittleEndian(span[4..]);
            var sphereZ = BinaryPrimitives.ReadSingleLittleEndian(span[8..]);
            var sphereR = BinaryPrimitives.ReadSingleLittleEndian(span[12..]);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(span[0x1C..]);
            var u1 = BinaryPrimitives.ReadInt32LittleEndian(span[0x20..]);
            var sibling = BinaryPrimitives.ReadInt32LittleEndian(span[0x28..]);
            var groupChecksum = BinaryPrimitives.ReadUInt32LittleEndian(span[0x2C..]);
            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(span[0x30..]);
            var colour = BinaryPrimitives.ReadUInt32LittleEndian(span[0x3C..]);
            var textureChecksum = BinaryPrimitives.ReadUInt32LittleEndian(span[0x44..]);
            var nextLod = BinaryPrimitives.ReadInt32LittleEndian(span[0x4C..]);
            var isLeaf = (flags & Ps2GeomFile.NodeFlagLeaf) != 0;
            var sceneObject = (flags & Ps2GeomFile.NodeFlagObject) != 0 ? checksum : owner;
            var part = (sbyte)span[PartOffset] is var own and >= 0 ? own : ownerPart;

            if (isLeaf && u1 != -1)
            {
                var dmaAbs64 = (long)baseOffset + u1;
                if (dmaAbs64 >= 0 && dmaAbs64 <= data.Length - 8L)
                {
                    var dmaAbs = (int)dmaAbs64;
                    var center = new Vector3(sphereX, sphereY, sphereZ);
                    var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromDma(data, dmaAbs, center,
                        out var batchStarts, step);
                    var gsCtx = Ps2GeomVifVertexDecoder.ExtractGsContextFromDma(data, dmaAbs);

                    if (vertices.Length > 0)
                    {
                        var leaf = new Ps2GeomLeaf
                        {
                            Checksum = checksum,
                            SceneObject = sceneObject,
                            TextureChecksum = textureChecksum,
                            GroupChecksum = groupChecksum,
                            Colour = colour,
                            Flags = flags,
                            BoundingSphere = new Vector4(sphereX, sphereY, sphereZ, sphereR),
                            Vertices = vertices,
                            SourceBatchStarts = batchStarts,
                            DmaTex0 = gsCtx.Tex0,
                            DmaTex1 = gsCtx.Tex1,
                            DmaMipTbp1 = gsCtx.MipTbp1,
                            DmaMipTbp2 = gsCtx.MipTbp2,
                            DmaClamp1 = gsCtx.Clamp1,
                            DmaAlpha1 = gsCtx.Alpha1,
                            DmaTest1 = gsCtx.Test1,
                            DmaFrame1 = gsCtx.Frame1,
                            DmaTexa = gsCtx.Texa,
                            SourceGsContext = gsCtx
                        };
                        leaves.Add(parts?.FindByBone(part) is { } place ? leaf.MovedTo(place) : leaf);
                    }
                }
            }

            if (nextLod != -1)
            {
                stack.Push((nextLod, owner, ownerPart));
            }

            if (sibling != -1)
            {
                stack.Push((sibling, owner, ownerPart));
            }

            if (!isLeaf && u1 != -1)
            {
                stack.Push((u1, sceneObject, part));
            }
        }
    }
}

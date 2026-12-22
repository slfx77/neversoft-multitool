using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

internal static class Ps2GeomVifVertexDecoder
{
    private const float UvScale = 1f / 4096f;

    internal static Ps2Vertex[] ExtractVerticesFromDma(byte[] data, int dmaOffset, Vector3 center)
        => ExtractVerticesFromDma(data, dmaOffset, center, out _);

    internal static Ps2Vertex[] ExtractVerticesFromDma(byte[] data, int dmaOffset, Vector3 center,
        out int[] batchStarts, float positionScale = Ps2MdlUnit.InchStep)
    {
        batchStarts = [];
        var qwc = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(dmaOffset));
        var pStart = dmaOffset + 8;
        var pEnd = dmaOffset + 16 + (qwc << 4);

        if (pEnd > data.Length)
        {
            return [];
        }

        return ExtractVerticesFromVif(data, pStart, pEnd, center, out batchStarts, positionScale);
    }

    /// <summary>
    ///     Walk the VIF stream and emit one <see cref="Ps2GeomBatch" /> per MSCAL boundary,
    ///     preserving the per-batch VIF byte range so callers can extract a fresh GS context
    ///     per batch.
    /// </summary>
    internal static List<Ps2GeomBatch> ExtractBatchesFromVif(
        byte[] data, int pStart, int pEnd, Vector3 center, float positionScale = Ps2MdlUnit.InchStep)
    {
        var decoded = new List<Ps2GeomBatch>();
        var batches = ParseBatches(data, pStart, pEnd);
        foreach (var (batch, batchStart, batchEnd) in batches)
        {
            if (batch.PositionCount == 0)
            {
                continue;
            }

            var verts = BuildVertices(data, batch, center, false, positionScale);
            if (verts.Length > 0)
            {
                decoded.Add(new Ps2GeomBatch(verts, batchStart, batchEnd));
            }
        }

        return decoded;
    }

    internal static Ps2Vertex[] ExtractVerticesFromVif(byte[] data, int pStart, int pEnd, Vector3 center)
        => ExtractVerticesFromVif(data, pStart, pEnd, center, out _);

    /// <summary>Also retains independent VIF batch boundaries without changing the compatibility vertex array.</summary>
    internal static Ps2Vertex[] ExtractVerticesFromVif(byte[] data, int pStart, int pEnd, Vector3 center,
        out int[] batchStarts, float positionScale = Ps2MdlUnit.InchStep)
    {
        batchStarts = [];
        var batches = ParseBatches(data, pStart, pEnd);
        if (batches.Count == 0)
        {
            return [];
        }

        var allVertices = new List<Ps2Vertex>();
        var starts = new List<int>();
        var firstBatchEmitted = false;
        foreach (var (batch, _, _) in batches)
        {
            if (batch.PositionCount == 0)
            {
                continue;
            }

            // Force strip restart on the first vertex of every batch after the first so
            // we never form a phantom triangle that bridges two MSCAL batches.
            var verts = BuildVertices(data, batch, center, firstBatchEmitted, positionScale);
            if (verts.Length == 0)
            {
                continue;
            }

            starts.Add(allVertices.Count);
            allVertices.AddRange(verts);
            firstBatchEmitted = true;
        }

        batchStarts = starts.ToArray();
        return allVertices.ToArray();
    }

    /// <summary>
    ///     Parse the VIF stream into a list of batches split by MSCAL. Each batch entry
    ///     records its VIF byte range (start/end, with end pointing just past the MSCAL
    ///     that closed it) so callers can scan for a per-batch GS context.
    /// </summary>
    private static List<(VifBatch Batch, int BatchStart, int BatchEnd)> ParseBatches(
        byte[] data, int pStart, int pEnd)
    {
        if (pStart < 0 || pEnd < pStart || pEnd > data.Length)
        {
            return [];
        }

        var batches = new List<(VifBatch, int, int)>();
        var currentBatch = new VifBatch();
        var stmodActive = false;
        var currentBatchStart = pStart;
        // Level-MDL sub-chunks share one VU1 setup and emit position-only UNPACKs
        // between MSCALs. Once we've seen ONE position UNPACK (cmd byte X), later
        // UNPACKs with the same cmd byte at the START of a new sub-chunk are also
        // positions — even without a fresh STMOD. Tracking the cmd byte keeps us
        // safe for car MDLs where positions are always V4_32 and subsequent
        // UNPACKs of different cmd bytes (colors/UVs/normals) still fall through.
        byte lastPositionUnpackCmd = 0;

        var pCode = pStart;
        while (pCode < pEnd)
        {
            if (pEnd - pCode < 4)
            {
                return [];
            }

            var cmd = data[pCode + 3];
            var nextCode = VifNextCode(data, pCode, pEnd);
            if (nextCode <= pCode || nextCode > pEnd || nextCode > data.Length)
            {
                return [];
            }

            if ((cmd & 0x7F) == 0x05)
            {
                stmodActive = data[pCode] == 1;
                pCode = nextCode;
                continue;
            }

            if ((cmd & 0x7F) == 0x14)
            {
                var batchEnd = nextCode;
                if (currentBatch.PositionOffset >= 0)
                {
                    batches.Add((currentBatch, currentBatchStart, batchEnd));
                }

                currentBatch = new VifBatch();
                stmodActive = false;
                currentBatchStart = batchEnd;
                pCode = batchEnd;
                continue;
            }

            if ((cmd & 0x60) == 0x60)
            {
                var vn = (cmd >> 2) & 3;
                var vl = cmd & 3;
                var num = data[pCode + 2];
                var unpackAddress = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pCode)) & 0x03FF;
                var unpackDataOffset = pCode + 4;

                var matchesLastPositionCmd =
                    lastPositionUnpackCmd != 0 &&
                    (cmd & 0x7E) == 0x6C &&
                    currentBatch is
                    {
                        PositionOffset: < 0, ColorOffset: < 0,
                        UvOffset: < 0, NormalOffset: < 0
                    } &&
                    num > 1;

                if (stmodActive && (cmd & 0x7E) == 0x6C)
                {
                    currentBatch.PositionOffset = unpackDataOffset;
                    currentBatch.PositionCount = num;
                    currentBatch.PositionIs16Bit = (cmd & 0x01) != 0;
                    lastPositionUnpackCmd = cmd;
                    stmodActive = false;
                }
                else if (matchesLastPositionCmd)
                {
                    currentBatch.PositionOffset = unpackDataOffset;
                    currentBatch.PositionCount = num;
                    currentBatch.PositionIs16Bit = (cmd & 0x01) != 0;
                }
                else if (num > 1)
                {
                    if (vn == 1)
                    {
                        currentBatch.UvOffset = unpackDataOffset;
                        currentBatch.UvCount = num;
                        currentBatch.UvIs16Bit = vl == 1;
                        currentBatch.UvIs32Bit = vl == 0;
                        currentBatch.UvComponentCount = 2;
                    }
                    else if (vn == 2 && vl == 1 && unpackAddress == 0x007 && currentBatch.UvOffset < 0)
                    {
                        // Some THAW worldzone batches store texture coordinates as V3_16
                        // at VU address 0x007: S, T, and Q/unused. Treat the first two
                        // components as UVs. Without this, Santa Monica boardwalk/shadow
                        // leaves render with no UVs and smear a single texel across the mesh.
                        currentBatch.UvOffset = unpackDataOffset;
                        currentBatch.UvCount = num;
                        currentBatch.UvIs16Bit = true;
                        currentBatch.UvIs32Bit = false;
                        currentBatch.UvComponentCount = 3;
                    }
                    else if (vn == 2 && vl == 1)
                    {
                        currentBatch.NormalOffset = unpackDataOffset;
                        currentBatch.NormalCount = num;
                    }
                    else if (vn == 3 && vl == 2)
                    {
                        currentBatch.ColorOffset = unpackDataOffset;
                        currentBatch.ColorCount = num;
                        currentBatch.ColorIs3Byte = false;
                    }
                    else if (vn == 2 && vl == 2 && currentBatch.ColorOffset < 0)
                    {
                        currentBatch.ColorOffset = unpackDataOffset;
                        currentBatch.ColorCount = num;
                        currentBatch.ColorIs3Byte = true;
                    }
                }
            }

            pCode = nextCode;
        }

        if (currentBatch.PositionOffset >= 0)
        {
            batches.Add((currentBatch, currentBatchStart, pEnd));
        }

        return batches;
    }

    /// <summary>
    ///     Read one batch's vertex attributes into <see cref="Ps2Vertex" /> records. Positions
    ///     outside a sane envelope (±200k units) are treated as a sign of misidentified UNPACKs
    ///     and drop the whole batch.
    /// </summary>
    private static Ps2Vertex[] BuildVertices(byte[] data, VifBatch batch, Vector3 center, bool forceFirstRestart,
        float positionScale)
    {
        if (batch.PositionCount == 0)
        {
            return [];
        }

        // World z_bh fits in ±20,000 units, but Project 8's PS2 default sky is American
        // Wasteland's dome made 8.6 times larger and reaches 663,614 units. Misread
        // attributes cannot be told apart by size (UV sint16 / 16 and packed normal
        // sint16 / 16 both stay near 2k); what this keeps out is float bits read as
        // integers, which land in the tens of millions.
        const float sanityLimit = 2_000_000f;
        for (var i = 0; i < batch.PositionCount; i++)
        {
            var preview = ReadPosition(data, batch, i, center, positionScale);
            if (!preview.HasValue)
            {
                return [];
            }

            var (px0, py0, pz0, _) = preview.Value;
            if (!float.IsFinite(px0) || !float.IsFinite(py0) || !float.IsFinite(pz0) ||
                Math.Abs(px0) > sanityLimit || Math.Abs(py0) > sanityLimit || Math.Abs(pz0) > sanityLimit)
            {
                return [];
            }
        }

        var verts = new List<Ps2Vertex>(batch.PositionCount);
        for (var i = 0; i < batch.PositionCount; i++)
        {
            var position = ReadPosition(data, batch, i, center, positionScale);
            if (!position.HasValue)
            {
                break;
            }

            var (px, py, pz, sourceW) = position.Value;
            var isStripRestart = (sourceW & 0x8000) != 0;
            var (u, v, hasUv) = ReadUv(data, batch, i);
            var (cr, cg, cb, ca, hasColor) = ReadColor(data, batch, i);
            var (normal, hasNormal) = ReadNormal(data, batch, i);

            if (i == 0 && forceFirstRestart)
            {
                isStripRestart = true;
            }

            verts.Add(new Ps2Vertex(
                new Vector3(px, py, pz), normal,
                cr, cg, cb, ca, u, v,
                hasNormal, hasColor, hasUv, isStripRestart)
            { SourcePositionW = sourceW });
        }

        return verts.ToArray();
    }

    internal static int VifNextCode(byte[] data, int offset, int end)
    {
        if (offset >= end || offset + 4 > data.Length)
        {
            return end;
        }

        var cmd = data[offset + 3];
        if ((cmd & 0x60) != 0x60)
        {
            return (cmd & 0x7F) switch
            {
                0x00 or 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07
                    or 0x10 or 0x11 or 0x13 or 0x14 or 0x15 or 0x17 => offset + 4,
                0x20 => offset + 8,
                0x30 or 0x31 => offset + 20,
                0x4A => offset + (data[offset + 2] << 3) + 4,
                0x50 or 0x51 => offset + (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)) << 4) + 4,
                _ => offset + 4
            };
        }

        var vn = (cmd >> 2) & 3;
        var vl = cmd & 3;
        var num = data[offset + 2];
        var dimension = vn + 1;
        var bitLength = 32 >> vl;
        var dataSize = ((bitLength * dimension * num + 31) >> 5) << 2;
        return offset + 4 + dataSize;
    }

    internal static Ps2GeomGsContext ExtractGsContextFromDma(byte[] data, int dmaOffset)
    {
        if (dmaOffset + 16 > data.Length)
        {
            return new Ps2GeomGsContext();
        }

        var qwc = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(dmaOffset));
        var pStart = dmaOffset + 16;
        var pEnd = dmaOffset + 16 + (qwc << 4);
        if (pEnd > data.Length)
        {
            return new Ps2GeomGsContext();
        }

        return ExtractGsContextFromVif(data, pStart, pEnd);
    }

    internal static Ps2GeomGsContext ExtractGsContextFromVif(byte[] data, int pStart, int pEnd)
    {
        var context = ExtractSetupContextFromVif(data, pStart, pEnd);
        Ps2GeomDrawTag.Apply(ref context, data, pStart, pEnd);
        return context;
    }

    private static Ps2GeomGsContext ExtractSetupContextFromVif(byte[] data, int pStart, int pEnd)
    {
        var ctx = new Ps2GeomGsContext();

        var pCode = pStart;
        while (pCode < pEnd && pCode + 4 <= data.Length)
        {
            var cmd = data[pCode + 3];
            var num = data[pCode + 2];

            if ((cmd & 0x7F) == 0x6C && num == 1)
            {
                var nextP = pCode + 4 + 16;
                if (nextP + 4 > data.Length)
                {
                    break;
                }

                var nextCmd = data[nextP + 3];
                var nextNum = data[nextP + 2];
                if ((nextCmd & 0x7F) != 0x68 || nextNum <= 0)
                {
                    pCode = VifNextCode(data, pCode, pEnd);
                    continue;
                }

                var sourceStateIsBounded = nextP + 4 + nextNum * 12 <= pEnd &&
                                           nextP + 4 + nextNum * 12 <= data.Length;
                if (sourceStateIsBounded && Ps2GeomGsSource.TryReadGifPrim(data.AsSpan(pCode + 4, 16), nextNum, out var prim))
                {
                    Ps2GeomGsSource.Apply(ref ctx, 0x00, prim);
                }
                var regDataStart = nextP + 4;
                for (var i = 0; i < nextNum; i++)
                {
                    var off = regDataStart + i * 12;
                    if (off + 12 > data.Length)
                    {
                        break;
                    }

                    var lo32 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off));
                    var hi32 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 4));
                    var reg = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 8));
                    var value = ((ulong)hi32 << 32) | lo32;

                    Ps2GeomGsSource.Apply(ref ctx, reg, value);
                }
                if (!Ps2GeomGsSource.IsPackedAdTag(data.AsSpan(pCode + 4, 16), nextNum))
                {
                    ctx.Present &= Ps2GeomGsSource.LegacyRegisters;
                }
                if (!sourceStateIsBounded)
                {
                    // Keep historical compatibility fields, but do not claim borrowed
                    // next-batch bytes as observed state in native preparation.
                    ctx.Present = GsRegisterMask.None;
                }

                return ctx;
            }

            pCode = VifNextCode(data, pCode, pEnd);
        }

        return ctx;
    }

    private static (float X, float Y, float Z, uint SourceW)? ReadPosition(
        byte[] data,
        VifBatch batch,
        int index,
        Vector3 center,
        float positionScale)
    {
        if (batch.PositionIs16Bit)
        {
            var off = batch.PositionOffset + index * 8;
            if (off + 8 > data.Length)
            {
                return null;
            }

            var sx = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off));
            var sy = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off + 2));
            var sz = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off + 4));
            var sw = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(off + 6));
            return (sx * positionScale + center.X, sy * positionScale + center.Y, sz * positionScale + center.Z,
                sw);
        }

        var off32 = batch.PositionOffset + index * 16;
        if (off32 + 16 > data.Length)
        {
            return null;
        }

        var x = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off32));
        var y = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off32 + 4));
        var z = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off32 + 8));
        var w = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off32 + 12));
        return (x * positionScale + center.X, y * positionScale + center.Y, z * positionScale + center.Z,
            w);
    }

    private static (float U, float V, bool HasUv) ReadUv(byte[] data, VifBatch batch, int index)
    {
        if (batch.UvOffset < 0 || index >= batch.UvCount)
        {
            return (0, 0, false);
        }

        if (batch.UvIs16Bit)
        {
            var componentCount = Math.Max(batch.UvComponentCount, 2);
            var off = batch.UvOffset + index * componentCount * 2;
            if (off + 4 > data.Length)
            {
                return (0, 0, false);
            }

            return (
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off)) * UvScale,
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off + 2)) * UvScale,
                true);
        }

        if (!batch.UvIs32Bit)
        {
            return (0, 0, false);
        }

        var componentCount32 = Math.Max(batch.UvComponentCount, 2);
        var off32 = batch.UvOffset + index * componentCount32 * 4;
        if (off32 + 8 > data.Length)
        {
            return (0, 0, false);
        }

        return (
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off32)) * UvScale,
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(off32 + 4)) * UvScale,
            true);
    }

    private static (byte R, byte G, byte B, byte A, bool HasColor) ReadColor(byte[] data, VifBatch batch, int index)
    {
        if (batch.ColorOffset < 0 || index >= batch.ColorCount)
        {
            return (128, 128, 128, 128, false);
        }

        if (batch.ColorIs3Byte)
        {
            var off = batch.ColorOffset + index * 3;
            if (off + 3 > data.Length)
            {
                return (128, 128, 128, 128, false);
            }

            return (data[off], data[off + 1], data[off + 2], 128, true);
        }

        var off32 = batch.ColorOffset + index * 4;
        if (off32 + 4 > data.Length)
        {
            return (128, 128, 128, 128, false);
        }

        return (data[off32], data[off32 + 1], data[off32 + 2], data[off32 + 3], true);
    }

    private static (Vector3 Normal, bool HasNormal) ReadNormal(byte[] data, VifBatch batch, int index)
    {
        if (batch.NormalOffset < 0 || index >= batch.NormalCount)
        {
            return (Vector3.UnitY, false);
        }

        var off = batch.NormalOffset + index * 6;
        if (off + 6 > data.Length)
        {
            return (Vector3.UnitY, false);
        }

        var nx = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off));
        var ny = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off + 2));
        var nz = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(off + 4));
        var normal = new Vector3(nx / 32767f, ny / 32767f, nz / 32767f);
        var length = normal.Length();
        if (length > 0.001f)
        {
            normal /= length;
        }
        else
        {
            normal = Vector3.UnitY;
        }

        return (normal, true);
    }

    /// <summary>
    ///     Per-batch result for the level-MDL path. Each batch corresponds to one MSCAL kick
    ///     in the VIF stream; level-MDL leaves with 2+ MSCALs need to be emitted as separate
    ///     Ps2GeomLeaf objects so each batch can carry its own GS context / TEX0.
    /// </summary>
    internal readonly record struct Ps2GeomBatch(Ps2Vertex[] Vertices, int VifStart, int VifEnd);

    private struct VifBatch()
    {
        public int PositionOffset = -1;
        public int PositionCount;
        public bool PositionIs16Bit;
        public int UvOffset = -1;
        public int UvCount;
        public bool UvIs16Bit;
        public bool UvIs32Bit;
        public int UvComponentCount;
        public int NormalOffset = -1;
        public int NormalCount;
        public int ColorOffset = -1;
        public int ColorCount;
        public bool ColorIs3Byte;

    }
}

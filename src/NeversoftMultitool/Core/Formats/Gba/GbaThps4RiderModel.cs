using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The THPS4 GBA <b>3D models</b> — the same real-time software-rendered
///     morph-target family as THPS3's rider (<see cref="GbaThps3RiderModel" />),
///     repackaged behind an <c>S3D</c> version-6 section table. The cart carries
///     six of them; record 0 is the playable rider.
///     <para>
///         <b>Container.</b> A directory of <c>{u32 modelPointer, u32 lz77Flag}</c>
///         records, located by shape: the only run in the ROM where every pointer
///         resolves to an <c>S3D\x06</c> payload, raw when the flag is 0 and through
///         the BIOS decompressor when it is 1. THPS4 has exactly one such run, of
///         exactly six records, at <c>0x080C198C</c>.
///     </para>
///     <para>
///         <b>Header</b>, 19 words, every offset relative to the <c>S3D</c> tag:
///         <c>
///             {tag, frameStride, tickCount, clipCount, vertexCounts, faceCounts,
///             remap, clipTable, faceBank == 0x4C, poseBase, static[4], frameOffset[4],
///             extra}
///         </c>
///         . <c>vertexCounts</c> and <c>faceCounts</c> are NOT scalars —
///         each is four BYTES, one per rigid part, zero where the part is absent.
///         That reading is what closes the format: the cumulative face-count bytes
///         slice the face bank so that slice <i>i</i> indexes exactly
///         <c>[0, vertexCount_i - 1]</c> with every index used, in all six models,
///         and model 1's four numbers are byte-for-byte THPS3's own mesh header
///         (115/24 vertices, 215/28 faces).
///     </para>
///     <para>
///         <b>Frame layout</b>, exact on all six models:
///         <c>
///             frameStride == 4 + 3·ceil4(vertexCounts[0]) + Σ (8 if part i is static
///             else 3·vertexCounts[i])
///         </c>
///         , and the frame offsets that layout predicts
///         equal the stored <c>frameOffset[]</c> words — the header states what the
///         layout implies, a redundancy a wrong reading cannot produce. A frame is a
///         4-byte header, then part 0's vertices as packed s8 triples in
///         <c>ceil4</c> slots, then one 8-byte record per rigid part.
///         <b>Proven live</b>: the running engine's descriptor at EWRAM
///         <c>0x02031688</c> holds <c>poseBase + frame·frameStride</c> exactly in
///         four separate captures, and its neighbour is that pointer + 4 — which IS
///         <c>frameOffset[0]</c>, the vertex array.
///     </para>
///     <para>
///         <b>Faces</b> are THPS3's grammar unchanged (12 bytes
///         <c>{v0,v1,v2, 0, u0,v0,u1,v1,u2,v2, material, flag}</c>, 6.2 fixed-point
///         texels of a 64×64 page) with one difference: indices are <b>part-local</b>
///         here, where THPS3's second part indexed the global array.
///     </para>
///     <para>
///         <b>Clips</b> are stated, not inferred: <c>clipCount</c> and
///         <c>tickCount</c> are header fields and THPS3's "furthest tick, aligned,
///         equals the region" closure does NOT hold (model 0's furthest tick is
///         19,581 against 22,001 entries — the remap is sparse, and every one of the
///         15,993 ticks no clip covers is zero). What does hold, 6/6:
///         <c>remap + 2·tickCount == clipTable</c>, every remap entry is a real
///         frame, and the container ends where the next model's pointer begins.
///     </para>
///     <para>
///         <b>Rotation is NOT decoded.</b> Each rigid part's record is a signed
///         translation triple, a zero pad, and four bytes whose top two bits are zero
///         in every one of 11,688 measurements. Split as three 10-bit signed fields
///         the first is bounded to ±256 while the others use the full ±512 — the
///         signature of a Euler triple with the pitch in the middle, and a
///         head-to-body contact fit does pick a convention that places it there
///         (mean gap 0.77 units against 3.99 for translation alone). But the deck
///         does not corroborate it: the deck's own best convention differs, and it
///         barely beats its control. One part agreeing is a fit, not a closure, so
///         <see cref="ReadRigidPose" /> returns the raw bytes and nothing applies
///         them. The translation IS applied — it is proven by the same live
///         descriptor that proves the frame base.
///     </para>
/// </summary>
public static class GbaThps4RiderModel
{
    private const uint RomBase = 0x08000000;

    /// <summary>Directory record: <c>{u32 modelPointer, u32 lz77Flag}</c>.</summary>
    public const int DirectoryRecordSize = 8;

    /// <summary>The 19-word section table each model opens with.</summary>
    public const int HeaderSize = 0x4C;

    public const int FaceRecordSize = 12;
    public const int FrameHeaderSize = 4;

    /// <summary>
    ///     A rigid part's per-frame record: a translation triple, a pad, and
    ///     four undecoded rotation bytes.
    /// </summary>
    public const int RigidRecordSize = 8;

    /// <summary>The header's per-part count bytes, hence the part ceiling.</summary>
    public const int MaxParts = 4;

    /// <summary>The textured rasterizer's page, as on THPS3.</summary>
    public const int TexturePageSize = 64;

    /// <summary>
    ///     Validates an already decompressed S3D version-6 model, independently of
    ///     the cartridge directory. SourceOffset is provenance only, so named
    ///     containers such as Zodiac's modldata bank need no fabricated ROM.
    ///     The supplied array is retained by the returned model.
    /// </summary>
    public static ModelInfo? TryParsePayload(byte[] data, int index = 0, uint sourceOffset = 0,
        bool compressed = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (index < 0 || !HasTag(data))
        {
            return null;
        }

        // Bound all arithmetic before passing the payload to the common model
        // validator, whose original callers supplied ROM-derived section bounds.
        var stride = ReadU32(data, 4);
        var ticks = ReadU32(data, 8);
        var clips = ReadU32(data, 12);
        var remap = ReadU32(data, 24);
        var clipTable = ReadU32(data, 28);
        var pose = ReadU32(data, 36);
        if (stride == 0 || stride > data.Length || ticks == 0 || ticks > data.Length / 2
            || clips > 0x10000 || remap < HeaderSize || pose < HeaderSize || pose >= remap
            || remap + 2UL * ticks != clipTable
            || ((clipTable + 4UL * clips + 3) & ~3UL) != (ulong)data.Length)
        {
            return null;
        }

        for (var part = 0; part < MaxParts; part++)
        {
            var staticOffset = ReadU32(data, (10 + part) * 4);
            var frameOffset = ReadU32(data, (14 + part) * 4);
            if (frameOffset > stride || staticOffset > pose
                                     || (staticOffset != 0 && (staticOffset < HeaderSize
                                                               || staticOffset + 3UL * data[16 + part] > pose)))
            {
                return null;
            }
        }

        var extra = ReadU32(data, 72);
        if (extra > data.Length)
        {
            return null;
        }

        for (var clip = 0; clip < clips; clip++)
        {
            var at = (int)clipTable + clip * 4;
            var first = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at, 2));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2, 2));
            if ((uint)first + count > ticks)
            {
                return null;
            }
        }

        return TryClose(index, sourceOffset, compressed, data);
    }

    /// <summary>
    ///     Locates and closes the complex, or null when this ROM does not carry it
    ///     (only THPS4 GBA does; THPS2's skater, THPS3's rider and Downhill Jam's
    ///     are different containers and their carts decline here).
    /// </summary>
    public static Complex? TryLocate(ReadOnlySpan<byte> rom)
    {
        for (var offset = 0; offset + DirectoryRecordSize <= rom.Length; offset += 4)
        {
            if (TryReadPayload(rom, offset) == null)
            {
                continue;
            }
            // A run start: the record before must not itself resolve.
            if (offset >= DirectoryRecordSize && TryReadPayload(rom, offset - DirectoryRecordSize) != null)
            {
                continue;
            }

            var models = new List<ModelInfo>();
            var index = 0;
            for (var at = offset;; at += DirectoryRecordSize, index++)
            {
                var payload = TryReadPayload(rom, at);
                if (payload == null)
                {
                    break;
                }

                var model = TryClose(index, ReadU32(rom, at), ReadU32(rom, at + 4) == 1, payload);
                if (model == null)
                {
                    models.Clear();
                    break;
                }

                models.Add(model);
            }

            if (models.Count >= 2)
            {
                return new Complex(offset, models);
            }
        }

        return null;
    }

    /// <summary>All face records, parts consecutive, indices part-local.</summary>
    public static List<Face> ReadFaces(ModelInfo model)
    {
        var faces = new List<Face>(model.PhysicalFaceCount);
        var offset = model.FaceBankOffset;
        foreach (var part in model.Parts)
        {
            for (var i = 0; i < part.FaceCount; i++)
            {
                var at = offset + i * FaceRecordSize;
                faces.Add(new Face(
                    part.Index, model.Data[at], model.Data[at + 1], model.Data[at + 2],
                    new TexCoord(model.Data[at + 4], model.Data[at + 5]),
                    new TexCoord(model.Data[at + 6], model.Data[at + 7]),
                    new TexCoord(model.Data[at + 8], model.Data[at + 9]),
                    model.Data[at + 10], model.Data[at + 11]));
            }

            offset += part.FaceCount * FaceRecordSize;
        }

        return faces;
    }

    /// <summary>
    ///     One part's vertices for a frame, in model space (s8, z-up): from
    ///     the frame for an in-frame part, from ROM for a static one.
    /// </summary>
    public static sbyte[][] ReadPartVertices(ModelInfo model, int part, int frame)
    {
        var info = model.Parts[part];
        var offset = info.IsStatic
            ? info.StaticOffset
            : model.PoseOffset + frame * model.FrameStride + info.FrameOffset;
        var result = new sbyte[info.VertexCount][];
        for (var i = 0; i < info.VertexCount; i++)
        {
            result[i] =
            [
                (sbyte)model.Data[offset + i * 3],
                (sbyte)model.Data[offset + i * 3 + 1],
                (sbyte)model.Data[offset + i * 3 + 2]
            ];
        }

        return result;
    }

    /// <summary>
    ///     A static part's per-frame pose. Null for part 0 and for a part
    ///     whose vertices are stored in the frame (those move by their vertices).
    /// </summary>
    public static RigidPose? ReadRigidPose(ModelInfo model, int part, int frame)
    {
        var info = model.Parts[part];
        if (part == 0 || !info.IsStatic)
        {
            return null;
        }

        var at = model.PoseOffset + frame * model.FrameStride + info.FrameOffset;
        return new RigidPose(
            (sbyte)model.Data[at], (sbyte)model.Data[at + 1], (sbyte)model.Data[at + 2],
            ReadU32(model.Data, at + 4));
    }

    /// <summary>
    ///     The frame's own leading triple. Varies per frame; purpose
    ///     unestablished, exactly as THPS3's, and never applied.
    /// </summary>
    public static (sbyte X, sbyte Y, sbyte Z) ReadFrameAnchor(ModelInfo model, int frame)
    {
        var at = model.PoseOffset + frame * model.FrameStride;
        return ((sbyte)model.Data[at], (sbyte)model.Data[at + 1], (sbyte)model.Data[at + 2]);
    }

    public static List<Clip> ReadClips(ModelInfo model)
    {
        var clips = new List<Clip>(model.ClipCount);
        for (var i = 0; i < model.ClipCount; i++)
        {
            clips.Add(new Clip(
                i,
                BinaryPrimitives.ReadUInt16LittleEndian(model.Data.AsSpan(model.ClipTableOffset + i * 4, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(model.Data.AsSpan(model.ClipTableOffset + i * 4 + 2, 2))));
        }

        return clips;
    }

    /// <summary>The physical frame a clip tick plays (through the tick→frame remap).</summary>
    public static int FrameForTick(ModelInfo model, int tick)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(model.Data.AsSpan(model.RemapOffset + tick * 2, 2));
    }

    /// <summary>One clip's frame per tick, in playback order.</summary>
    public static int[] ClipFrames(ModelInfo model, Clip clip)
    {
        var frames = new int[clip.TickCount];
        for (var t = 0; t < frames.Length; t++)
        {
            frames[t] = FrameForTick(model, clip.TickStart + t);
        }

        return frames;
    }

    private static byte[]? TryReadPayload(ReadOnlySpan<byte> rom, int recordOffset)
    {
        if (recordOffset < 0 || recordOffset + DirectoryRecordSize > rom.Length)
        {
            return null;
        }

        var pointer = ReadU32(rom, recordOffset);
        var flag = ReadU32(rom, recordOffset + 4);
        if (flag > 1 || pointer < RomBase || pointer >= RomBase + (uint)rom.Length)
        {
            return null;
        }

        var offset = (int)(pointer - RomBase);
        if (flag == 1)
        {
            // The directory states the stream, so a small model is still real —
            // below the content scanners' floor, as on THPS3.
            return GbaBiosLz77.TryDecompress(rom, offset, out var payload, out _, 1)
                   && HasTag(payload)
                ? payload
                : null;
        }

        if (offset + HeaderSize > rom.Length || !HasTag(rom[offset..]))
        {
            return null;
        }

        // A raw model is bounded by its own section table, not by the end of ROM.
        var length = RawLength(rom[offset..]);
        return length > 0 && offset + length <= rom.Length ? rom.Slice(offset, length).ToArray() : null;
    }

    private static bool HasTag(ReadOnlySpan<byte> data)
    {
        return data.Length >= HeaderSize && data[0] == (byte)'S' && data[1] == (byte)'3'
               && data[2] == (byte)'D' && data[3] == 6;
    }

    private static int RawLength(ReadOnlySpan<byte> data)
    {
        var clipTable = (int)ReadU32(data, 7 * 4);
        var clipCount = (int)ReadU32(data, 3 * 4);
        if (clipTable <= 0 || clipCount < 0 || clipCount > 0x10000)
        {
            return 0;
        }

        return (clipTable + clipCount * 4 + 3) & ~3;
    }

    private static ModelInfo? TryClose(int index, uint pointer, bool compressed, byte[] data)
    {
        if (data.Length < HeaderSize)
        {
            return null;
        }

        var stride = (int)ReadU32(data, 1 * 4);
        var tickCount = (int)ReadU32(data, 2 * 4);
        var clipCount = (int)ReadU32(data, 3 * 4);
        var remap = (int)ReadU32(data, 6 * 4);
        var clipTable = (int)ReadU32(data, 7 * 4);
        var faceBank = (int)ReadU32(data, 8 * 4);
        var pose = (int)ReadU32(data, 9 * 4);

        // The face bank is always the word after the header, and the clip table
        // sits exactly past the remap. Both hold in all six models.
        if (faceBank != HeaderSize || remap + 2 * tickCount != clipTable)
        {
            return null;
        }

        if (stride <= 0 || tickCount <= 0 || clipCount < 0 || pose <= 0 || pose >= remap)
        {
            return null;
        }

        if (clipTable + clipCount * 4 > data.Length || remap + 2 * tickCount > data.Length)
        {
            return null;
        }

        var parts = new List<Part>();
        var frameCursor = FrameHeaderSize;
        var predictedStride = FrameHeaderSize;
        for (var i = 0; i < MaxParts; i++)
        {
            int vertexCount = data[4 * 4 + i];
            int faceCount = data[5 * 4 + i];
            if (vertexCount == 0)
            {
                // An absent part must be absent everywhere.
                if (faceCount != 0 || ReadU32(data, (10 + i) * 4) != 0 || ReadU32(data, (14 + i) * 4) != 0)
                {
                    return null;
                }

                continue;
            }

            var staticOffset = (int)ReadU32(data, (10 + i) * 4);
            var frameOffset = (int)ReadU32(data, (14 + i) * 4);
            if (frameOffset != frameCursor)
            {
                return null; // the header must state the layout the sizes imply
            }

            var bytes = i == 0
                ? 3 * Ceil4(vertexCount)
                : staticOffset != 0
                    ? RigidRecordSize
                    : 3 * vertexCount;
            frameCursor += bytes;
            predictedStride += bytes;
            parts.Add(new Part(parts.Count, vertexCount, faceCount, staticOffset, frameOffset));
        }

        if (parts.Count == 0 || parts[0].IsStatic || predictedStride != stride)
        {
            return null;
        }

        if ((remap - pose) % stride != 0)
        {
            return null;
        }

        var frameCount = (remap - pose) / stride;
        if (frameCount <= 0)
        {
            return null;
        }

        // Every face slice must index exactly its own part's vertices, end to end.
        var offset = faceBank;
        var physicalFaces = 0;
        foreach (var part in parts)
        {
            if (offset + part.FaceCount * FaceRecordSize > data.Length)
            {
                return null;
            }

            var seen = new bool[part.VertexCount];
            for (var i = 0; i < part.FaceCount; i++)
            {
                var at = offset + i * FaceRecordSize;
                if (data[at + 3] != 0)
                {
                    return null; // byte 3 is the renderer's sort link; zero on disc
                }

                foreach (var corner in (ReadOnlySpan<byte>)[data[at], data[at + 1], data[at + 2]])
                {
                    if (corner >= part.VertexCount)
                    {
                        return null;
                    }

                    seen[corner] = true;
                }
            }

            if (Array.IndexOf(seen, false) >= 0)
            {
                return null;
            }

            offset += part.FaceCount * FaceRecordSize;
        }

        // The bank runs to the first section past it; the remainder is unclaimed.
        var bankEnd = parts.Where(p => p.IsStatic).Select(p => p.StaticOffset)
            .Concat([pose])
            .Where(o => o > faceBank)
            .DefaultIfEmpty(pose)
            .Min();
        if ((bankEnd - faceBank) % FaceRecordSize != 0)
        {
            return null;
        }

        physicalFaces = (bankEnd - faceBank) / FaceRecordSize;
        if (physicalFaces < parts.Sum(p => p.FaceCount))
        {
            return null;
        }

        for (var tick = 0; tick < tickCount; tick++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(remap + tick * 2, 2)) >= frameCount)
            {
                return null;
            }
        }

        return new ModelInfo(
            index, pointer, compressed, data, stride, tickCount, clipCount, remap, clipTable,
            faceBank, pose, frameCount, physicalFaces, parts);
    }

    private static int Ceil4(int value)
    {
        return (value + 3) / 4 * 4;
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    }

    /// <summary>
    ///     One rigid part. A part whose vertices live in ROM is
    ///     <see cref="IsStatic" />; otherwise they are stored per frame.
    /// </summary>
    public readonly record struct Part(
        int Index,
        int VertexCount,
        int FaceCount,
        int StaticOffset,
        int FrameOffset)
    {
        public bool IsStatic => StaticOffset != 0;
    }

    public readonly record struct TexCoord(byte U, byte V);

    public readonly record struct Face(
        int Part,
        int V0,
        int V1,
        int V2,
        TexCoord T0,
        TexCoord T1,
        TexCoord T2,
        byte Material,
        byte Flag);

    public readonly record struct Clip(int Index, int TickStart, int TickCount);

    /// <summary>
    ///     A rigid part's pose: the proven translation, and the rotation
    ///     bytes exactly as stored. Nothing in this codebase applies the rotation.
    /// </summary>
    public readonly record struct RigidPose(sbyte X, sbyte Y, sbyte Z, uint RawRotation)
    {
        /// <summary>
        ///     The rotation payload split as three 10-bit signed fields — the
        ///     shape the evidence supports, published for research. Which axis each
        ///     drives, and in what order and sign, is NOT established.
        /// </summary>
        public (int A, int B, int C) RotationFields => (
            Signed10(RawRotation), Signed10(RawRotation >> 10), Signed10(RawRotation >> 20));

        private static int Signed10(uint value)
        {
            var v = (int)(value & 0x3FF);
            return v >= 512 ? v - 1024 : v;
        }
    }

    /// <summary>One closed model.</summary>
    public sealed record ModelInfo(
        int Index,
        uint Pointer,
        bool Compressed,
        byte[] Data,
        int FrameStride,
        int TickCount,
        int ClipCount,
        int RemapOffset,
        int ClipTableOffset,
        int FaceBankOffset,
        int PoseOffset,
        int FrameCount,
        int PhysicalFaceCount,
        IReadOnlyList<Part> Parts)
    {
        /// <summary>
        ///     Faces the per-part counts do not claim. Model 0 has 28 of them,
        ///     addressing an extra vertex block with no per-frame record; they are
        ///     parsed but deliberately never exported (see the class summary).
        /// </summary>
        public int UnclaimedFaceCount => PhysicalFaceCount - Parts.Sum(p => p.FaceCount);

        public int VertexCount => Parts.Sum(p => p.VertexCount);
    }

    /// <summary>The whole model complex. <see cref="Rider" /> is record 0.</summary>
    public sealed record Complex(int DirectoryOffset, IReadOnlyList<ModelInfo> Models)
    {
        public ModelInfo Rider => Models[0];
    }
}

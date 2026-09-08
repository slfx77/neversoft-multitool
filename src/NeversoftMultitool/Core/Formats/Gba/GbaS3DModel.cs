using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The <c>S3D</c> version-11 model shared by THUG, THUG2 and American
///     Sk8land — the last generation of the same morph-target family as THPS3's
///     rider (<see cref="GbaThps3RiderModel" />) and THPS4's (<see cref="GbaThps4RiderModel" />),
///     generalised to up to seven rigid parts of which at most one is animated.
///     <para>
///         <b>Located by closure, not by the tag.</b> A record is accepted only
///         when every identity below holds, and that ladder alone identifies the
///         format: with the tag test removed and the header size left free, a
///         4-byte-aligned scan of THUG, THUG2, Sk8land, THPS3 and Downhill Jam —
///         48 MiB, ~94,000 candidates surviving the pre-gate — accepts exactly the 17
///         tagged records and nothing else, in both directions. The rung that does the
///         discriminating is the per-part index closure: before it the ladder stands at
///         111 accepts / 94 false positives, after it 17 / 0.
///     </para>
///     <para>
///         <b>Header</b>, 37 u32 = <c>0x94</c> bytes, the size stated in
///         <c>w[3]</c>, every offset record-relative:
///         <c>
///             {tag, frameStride, frameCount,
///             headerSize, staticEnd, faceCount[7], 0, vertexCount[7], 0,
///             staticVertexOffset[7], 0, frameOffset[7], 0}
///         </c>
///         . A part's
///         <c>staticVertexOffset</c> of zero means it is the animated one. The part
///         count is the leading non-zero run of the face counts; slot 8 is zero in
///         every record, so the arrays are read defensively and capped.
///     </para>
///     <para>
///         <b>Faces</b> are the family's 12-byte record with the material moved:
///         <c>{v0, v1, v2, material, u0,v0,u1,v1,u2,v2, group, 0}</c>, where THPS3 and
///         THPS4 keep the material at byte 10 and a flag at 11. Indices are
///         <b>part-local</b> — each part's faces span exactly <c>[0, vertexCount-1]</c>,
///         29 parts of 29 — and the texels are the same 6.2 fixed point into a 64×64
///         page. Byte 11 is zero on all 3,964 corpus faces; byte 10 is a small group
///         field (13 values over 0..19) and is not decoded.
///     </para>
///     <para>
///         <b>Geometry.</b> Static vertex blocks chain from the face bank's end,
///         each <c>3·ceil4(vertexCount)</c> bytes, landing exactly on <c>staticEnd</c>.
///         The pose stream is <c>frameCount × frameStride</c> bytes from there — exact
///         on all 17 records — and one frame is a 4-byte header then, per part in
///         order, either the animated part's <c>3·ceil4(v)</c> bytes or an 8-byte
///         record whose first three bytes are a translation ADDED to the stored
///         vertices. That translation is the same field THPS3's live capture proved,
///         and it is 9-14× smoother frame to frame than a shuffled control.
///     </para>
///     <para>
///         <b>Clips</b> are <c>{u16 frameStart, u16 frameCount}</c> and, unlike
///         the earlier carts, index frames directly — there is no tick→frame remap.
///         They form an exact contiguous partition of the pool, so the table
///         self-terminates when the running position reaches <c>frameCount</c>.
///     </para>
///     <para>
///         <b>A rider record can carry a prop, and every part is exported.</b>
///         THUG's and Sk8land's part 3 (49 vertices, 34 faces, the only user of
///         colours 142 and 143) is a <i>shopping cart</i> — a fan-triangulated basket
///         on a frame with four diamond wheels and a handle rail — and THUG2 ships one
///         too across its parts 5 and 6. It is parked: its translation is the same
///         <c>(-1,-3,0)</c> on 5,683 of 5,816 frames and moves only over the last five
///         clips (197-201, frames 5711-5815), where the skater is posed riding it.
///         <b>Nothing in the file says when to draw it</b> — the frame header's fourth
///         byte is zero on every frame, and the rigid record's byte 7 is 15 inside the
///         cart's own clips exactly as it is outside them, so neither is a visibility
///         gate. Per-part visibility is runtime state here as it is on PS1, so the
///         export keeps the geometry and the cart overlaps the skater in the clips
///         that leave it parked.
///     </para>
///     <para>
///         <b>Rotation is not applied.</b> The five bytes after each translation
///         carry 36 used bits (byte 7 is ≤ 15 on all 64,704 records) that read best as
///         three 12-bit fields, but that is the best of six candidate packings, not a
///         decode, so <see cref="RigidPose.RawRotation" /> is exposed and nothing
///         consumes it — the same position the two earlier carts' readers take.
///     </para>
/// </summary>
public static class GbaS3DModel
{
    /// <summary>The 37-word header, whose size the header itself states.</summary>
    public const int HeaderSize = 0x94;

    public const int FaceRecordSize = 12;
    public const int FrameHeaderSize = 4;

    /// <summary>
    ///     A static part's per-frame record: a translation triple then five
    ///     undecoded bytes.
    /// </summary>
    public const int RigidRecordSize = 8;

    /// <summary>
    ///     The header's per-part array width. Slot 8 is zero in every record,
    ///     so seven is the most that is ever used.
    /// </summary>
    public const int MaxParts = 7;

    /// <summary>The textured rasterizer's page, as on the earlier carts.</summary>
    public const int TexturePageSize = 64;

    private const int FaceCountWord = 5;
    private const int VertexCountWord = 13;
    private const int StaticOffsetWord = 21;
    private const int FrameOffsetWord = 29;

    /// <summary>
    ///     Every model in the ROM, in address order, or an empty list when the cart
    ///     carries none (THPS2, THPS3, THPS4 and Downhill Jam all decline).
    /// </summary>
    public static List<ModelInfo> FindModels(byte[] rom)
    {
        var models = new List<ModelInfo>();
        for (var offset = 0; offset + HeaderSize <= rom.Length; offset += 4)
        {
            if (rom[offset] != (byte)'S' || rom[offset + 1] != (byte)'3'
                                         || rom[offset + 2] != (byte)'D' || rom[offset + 3] != 0x0B)
            {
                continue;
            }

            var model = TryClose(rom, offset);
            if (model != null)
            {
                models.Add(model);
            }
        }

        return models;
    }

    /// <summary>All face records, parts consecutive, indices part-local.</summary>
    public static List<Face> ReadFaces(ModelInfo model)
    {
        var faces = new List<Face>(model.FaceCount);
        var at = model.FaceBankOffset;
        foreach (var part in model.Parts)
        {
            for (var i = 0; i < part.FaceCount; i++, at += FaceRecordSize)
            {
                faces.Add(new Face(
                    part.Index, model.Rom[at], model.Rom[at + 1], model.Rom[at + 2],
                    new TexCoord(model.Rom[at + 4], model.Rom[at + 5]),
                    new TexCoord(model.Rom[at + 6], model.Rom[at + 7]),
                    new TexCoord(model.Rom[at + 8], model.Rom[at + 9]),
                    model.Rom[at + 3], model.Rom[at + 10]));
            }
        }

        return faces;
    }

    /// <summary>
    ///     One part's vertices for a frame, in model space (s8, z-up): from
    ///     the frame for the animated part, from the static block otherwise.
    /// </summary>
    public static sbyte[][] ReadPartVertices(ModelInfo model, int part, int frame)
    {
        var info = model.Parts[part];
        var at = info.IsStatic
            ? model.Offset + info.StaticOffset
            : model.PoseOffset + frame * model.FrameStride + info.FrameOffset;
        var result = new sbyte[info.VertexCount][];
        for (var i = 0; i < info.VertexCount; i++)
        {
            result[i] =
            [
                (sbyte)model.Rom[at + i * 3],
                (sbyte)model.Rom[at + i * 3 + 1],
                (sbyte)model.Rom[at + i * 3 + 2]
            ];
        }

        return result;
    }

    /// <summary>
    ///     A static part's per-frame pose, or null for the animated part
    ///     (which moves by its own vertices).
    /// </summary>
    public static RigidPose? ReadRigidPose(ModelInfo model, int part, int frame)
    {
        var info = model.Parts[part];
        if (!info.IsStatic)
        {
            return null;
        }

        var at = model.PoseOffset + frame * model.FrameStride + info.FrameOffset;
        return new RigidPose(
            (sbyte)model.Rom[at], (sbyte)model.Rom[at + 1], (sbyte)model.Rom[at + 2],
            model.Rom.AsSpan(at + 3, 5).ToArray());
    }

    /// <summary>The frame's own leading triple. Varies per frame, undecoded, never applied.</summary>
    public static (sbyte X, sbyte Y, sbyte Z) ReadFrameAnchor(ModelInfo model, int frame)
    {
        var at = model.PoseOffset + frame * model.FrameStride;
        return ((sbyte)model.Rom[at], (sbyte)model.Rom[at + 1], (sbyte)model.Rom[at + 2]);
    }

    public static List<Clip> ReadClips(ModelInfo model)
    {
        var clips = new List<Clip>(model.ClipCount);
        for (var i = 0; i < model.ClipCount; i++)
        {
            clips.Add(new Clip(
                i,
                BinaryPrimitives.ReadUInt16LittleEndian(model.Rom.AsSpan(model.ClipTableOffset + i * 4, 2)),
                BinaryPrimitives.ReadUInt16LittleEndian(model.Rom.AsSpan(model.ClipTableOffset + i * 4 + 2, 2))));
        }

        return clips;
    }

    /// <summary>One clip's frames, in playback order. These index the pool directly.</summary>
    public static int[] ClipFrames(Clip clip)
    {
        return [.. Enumerable.Range(clip.FrameStart, clip.FrameCount)];
    }

    private static ModelInfo? TryClose(byte[] rom, int offset)
    {
        if (offset + HeaderSize > rom.Length)
        {
            return null;
        }

        var stride = (int)ReadU32(rom, offset + 4);
        var frameCount = (int)ReadU32(rom, offset + 8);
        var headerSize = (int)ReadU32(rom, offset + 12);
        var staticEnd = (int)ReadU32(rom, offset + 16);
        if (headerSize != HeaderSize || stride <= 0 || frameCount <= 0 || staticEnd <= headerSize)
        {
            return null;
        }

        // The per-part arrays end at the first zero face count, and every array's
        // slot 8 must be the terminator.
        if (ReadU32(rom, offset + (FaceCountWord + MaxParts) * 4) != 0
            || ReadU32(rom, offset + (VertexCountWord + MaxParts) * 4) != 0
            || ReadU32(rom, offset + (StaticOffsetWord + MaxParts) * 4) != 0
            || ReadU32(rom, offset + (FrameOffsetWord + MaxParts) * 4) != 0)
        {
            return null;
        }

        var parts = new List<Part>(MaxParts);
        for (var i = 0; i < MaxParts; i++)
        {
            var faceCount = (int)ReadU32(rom, offset + (FaceCountWord + i) * 4);
            if (faceCount == 0)
            {
                break;
            }

            var vertexCount = (int)ReadU32(rom, offset + (VertexCountWord + i) * 4);
            if (vertexCount is <= 0 or > 255)
            {
                return null;
            }

            parts.Add(new Part(
                i, vertexCount, faceCount,
                (int)ReadU32(rom, offset + (StaticOffsetWord + i) * 4),
                (int)ReadU32(rom, offset + (FrameOffsetWord + i) * 4)));
        }

        if (parts.Count == 0 || parts.Count(p => !p.IsStatic) > 1)
        {
            return null;
        }

        // The face bank sits one header in, and each part's faces must index
        // exactly that part's own vertices. This is the rung that discriminates.
        var faceBank = offset + headerSize;
        var at = faceBank;
        foreach (var part in parts)
        {
            if (at + (long)part.FaceCount * FaceRecordSize > rom.Length)
            {
                return null;
            }
            // Every index is inside the part AND the top one is touched. The
            // second half is what makes this the discriminating rung: a random
            // window's indices rarely reach exactly count-1. Note the weaker
            // form is deliberate — two records (THUG 0x0869A3EC and its
            // Sk8land twin) leave six of 173 vertices referenced by no face,
            // so requiring every index to be used would reject real models.
            var highest = -1;
            for (var i = 0; i < part.FaceCount; i++, at += FaceRecordSize)
            {
                if (rom[at + 11] != 0)
                {
                    return null;
                }

                foreach (var corner in (ReadOnlySpan<byte>)[rom[at], rom[at + 1], rom[at + 2]])
                {
                    if (corner >= part.VertexCount)
                    {
                        return null;
                    }

                    highest = Math.Max(highest, corner);
                }
            }

            if (highest != part.VertexCount - 1)
            {
                return null;
            }
        }

        // Static blocks chain from the bank's end and must land exactly on staticEnd.
        var cursor = at - offset;
        foreach (var part in parts)
        {
            if (!part.IsStatic)
            {
                continue;
            }

            if (part.StaticOffset != cursor)
            {
                return null;
            }

            cursor += 3 * Ceil4(part.VertexCount);
        }

        if (cursor != staticEnd)
        {
            return null;
        }

        // A frame is the header then one block per part, and the header's stated
        // frame offsets must be what that layout implies.
        var frameCursor = FrameHeaderSize;
        foreach (var part in parts)
        {
            if (part.FrameOffset != frameCursor)
            {
                return null;
            }

            frameCursor += part.IsStatic ? RigidRecordSize : 3 * Ceil4(part.VertexCount);
        }

        if (frameCursor != stride)
        {
            return null;
        }

        var pose = offset + staticEnd;
        if (pose + (long)stride * frameCount > rom.Length)
        {
            return null;
        }

        // The clip table partitions the pool exactly and so terminates itself.
        var clipTable = pose + stride * frameCount;
        var clipCount = 0;
        var position = 0;
        while (position < frameCount)
        {
            var entry = clipTable + clipCount * 4;
            if (entry + 4 > rom.Length)
            {
                return null;
            }

            int start = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(entry, 2));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(entry + 2, 2));
            if (start != position || count <= 0 || position + count > frameCount)
            {
                return null;
            }

            position += count;
            clipCount++;
        }

        return new ModelInfo(
            offset, rom, stride, frameCount, staticEnd, faceBank, pose, clipTable, clipCount, parts);
    }

    private static int Ceil4(int value)
    {
        return (value + 3) / 4 * 4;
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
    }

    public readonly record struct Part(
        int Index,
        int VertexCount,
        int FaceCount,
        int StaticOffset,
        int FrameOffset)
    {
        /// <summary>False for the one part whose vertices are stored per frame.</summary>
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
        byte Group);

    /// <summary>A clip, indexing FRAMES directly — this generation has no remap.</summary>
    public readonly record struct Clip(int Index, int FrameStart, int FrameCount);

    /// <summary>
    ///     A static part's per-frame pose: the proven translation, and the
    ///     rotation bytes exactly as stored. Nothing applies the rotation.
    /// </summary>
    public readonly record struct RigidPose(sbyte X, sbyte Y, sbyte Z, byte[] RawRotation);

    public sealed record ModelInfo(
        int Offset,
        byte[] Rom,
        int FrameStride,
        int FrameCount,
        int StaticEndOffset,
        int FaceBankOffset,
        int PoseOffset,
        int ClipTableOffset,
        int ClipCount,
        IReadOnlyList<Part> Parts)
    {
        public int VertexCount => Parts.Sum(p => p.VertexCount);
        public int FaceCount => Parts.Sum(p => p.FaceCount);

        /// <summary>The record's whole extent, header through clip table.</summary>
        public int TotalBytes => StaticEndOffset + FrameStride * FrameCount + ClipCount * 4;
    }
}

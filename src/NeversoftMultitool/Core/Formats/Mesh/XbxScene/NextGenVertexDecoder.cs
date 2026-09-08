using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Decodes the vertices of a later-revision next-gen scene mesh: positions,
///     authored normals, and the UV/colour attributes the attribute block carries.
/// </summary>
internal static class NextGenVertexDecoder
{
    /// <summary>
    ///     Two vertex layouts, chosen by the record itself. A real pointer at +0x60
    ///     means a <c>CAFEBAB4</c> descriptor and a batch chain of stride-32 position
    ///     vertices. <c>0xFFFFFFFF</c> means the descriptor-less layout: the whole
    ///     vertex — position first — sits in the +0x40 block at a per-mesh stride the
    ///     record states as <c>+0x4C / vertexCount</c>, observed from 16 to 56 bytes.
    ///     The two are perfectly disjoint and no file mixes them; every <c>.mdl</c>
    ///     and <c>.scn</c> uses the second, which is why the level scenes carry no
    ///     descriptor at all.
    /// </summary>
    internal static XbxVertex[] Read(
        byte[] data, int scene, HashSet<int> descriptors, int record, int vertexCount)
    {
        var pointer = ReadUInt32(data, record + 0x60);
        if (pointer == uint.MaxValue)
        {
            return ReadInline(data, scene, record, vertexCount);
        }

        var descriptor = scene + pointer;
        return descriptor > int.MaxValue || !descriptors.Contains((int)descriptor)
            ? []
            : ReadBatched(data, (int)descriptor, vertexCount);
    }

    /// <summary>
    ///     Exact native Project 8 / Proving Ground skin stream used by Xbox 360
    ///     and Project 8 PS3. The three
    ///     descriptor counts at +14/+18/+1C partition the batch headers, in order,
    ///     into one-, two-, and three-influence groups. The two stored weight lanes
    ///     are intentionally crossed relative to their byte order: +0E drives
    ///     palette slot 0, +0C drives slot 1, and class three assigns the residual
    ///     to slot 2.
    /// </summary>
    internal static XbxVertex[] ReadExactLaterSkin(
        byte[] data,
        int descriptor,
        int vertexCount,
        out int batchCount)
    {
        batchCount = 0;
        if (vertexCount <= 0 || descriptor < 0 || descriptor > data.Length - BufferDescriptorSize)
        {
            throw new InvalidDataException("Later native skin has an invalid vertex descriptor");
        }

        if (DescriptorShape(data, descriptor).DataOffset != BufferDescriptorSize)
        {
            throw new InvalidDataException("Later native skin uses an incompatible long descriptor shape");
        }

        var groupCounts = new int[3];
        long declaredBatches = 0;
        for (var group = 0; group < groupCounts.Length; group++)
        {
            var raw = ReadUInt32(data, descriptor + 0x14 + group * 4);
            if (raw > int.MaxValue)
            {
                throw new InvalidDataException("Later native skin batch-group count overflows");
            }

            groupCounts[group] = (int)raw;
            declaredBatches += raw;
        }

        // Every batch contributes at least one vertex, so this is both a bound and
        // a proof that the descriptor cannot make us walk an arbitrary header run.
        if (declaredBatches <= 0 || declaredBatches > vertexCount)
        {
            throw new InvalidDataException(
                $"Later native skin declares {declaredBatches} batches for {vertexCount} vertices");
        }

        var vertices = new XbxVertex[vertexCount];
        var produced = 0;
        var cursor = descriptor + 0x20;
        for (var group = 0; group < groupCounts.Length; group++)
        {
            var influenceClass = group + 1;
            for (var inGroup = 0; inGroup < groupCounts[group]; inGroup++)
            {
                RequireRange(data, cursor, BatchHeaderSize, "later native skin batch header");
                var rawBatchVertices = ReadUInt32(data, cursor);
                if (rawBatchVertices == 0 || rawBatchVertices > (uint)(vertexCount - produced))
                {
                    throw new InvalidDataException(
                        $"Later native skin batch count {rawBatchVertices} exceeds " +
                        $"the {vertexCount - produced} remaining vertices");
                }

                var count = (int)rawBatchVertices;
                var palette0 = data[cursor + 4];
                var palette1 = data[cursor + 5];
                var palette2 = data[cursor + 6];
                if (data[cursor + 7] != 0)
                {
                    throw new InvalidDataException("Later native skin palette slot 3 is non-zero");
                }

                if (influenceClass == 1 && (palette1 != 0 || palette2 != 0))
                {
                    throw new InvalidDataException(
                        "Later native one-influence skin batch has populated spare palette slots");
                }

                if (influenceClass == 2 && palette2 != 0)
                {
                    throw new InvalidDataException(
                        "Later native two-influence skin batch has a populated spare palette slot");
                }

                cursor += BatchHeaderSize;
                RequireRange(
                    data,
                    cursor,
                    checked(count * VertexStride),
                    "later native skin vertex batch");

                for (var i = 0; i < count; i++)
                {
                    var offset = cursor + i * VertexStride;
                    var position = ReadVec3(data, offset);
                    if (!float.IsFinite(position.X) ||
                        !float.IsFinite(position.Y) ||
                        !float.IsFinite(position.Z))
                    {
                        throw new InvalidDataException("Later native skin contains a non-finite position");
                    }

                    var firstLane = ReadUInt16(data, offset + 0x0C);
                    var secondLane = ReadUInt16(data, offset + 0x0E);
                    var laneSum = (uint)firstLane + secondLane;
                    if (laneSum > ushort.MaxValue)
                    {
                        throw new InvalidDataException("Later native skin weight lanes exceed 65535");
                    }

                    var residual = ushort.MaxValue - laneSum;

                    // The descriptor group states the number of palette slots
                    // available to the batch, not the number every vertex must
                    // use. Two-slot vertices may therefore have a zero first lane,
                    // and three-slot vertices may have a zero first lane or residual.
                    // The second lane is always populated. The one-slot compiler
                    // emits only its two canonical encodings, while a full two-lane
                    // sum is quantized to either 65534 or 65535.
                    var lanesMatchClass = influenceClass switch
                    {
                        1 => (firstLane == 0 && secondLane == ushort.MaxValue) ||
                             (firstLane == 4 && secondLane == ushort.MaxValue - 5),
                        2 => secondLane > 0 &&
                             laneSum >= ushort.MaxValue - 1 &&
                             secondLane >= firstLane,
                        3 => secondLane > 0 &&
                             secondLane >= firstLane &&
                             secondLane >= residual &&
                             (uint)firstLane + 3 >= residual &&
                             firstLane + residual > 0,
                        _ => false
                    };
                    if (!lanesMatchClass)
                    {
                        throw new InvalidDataException(
                            $"Later native skin class {influenceClass} has incompatible " +
                            $"weight lanes {firstLane}/{secondLane}");
                    }

                    var weight0 = influenceClass == 1 ? 1f : secondLane / 65535f;
                    var weight1 = influenceClass >= 2 ? firstLane / 65535f : 0f;
                    var weight2 = influenceClass == 3
                        ? residual / 65535f
                        : 0f;

                    vertices[produced++] = new XbxVertex
                    {
                        Position = position,
                        Normal = UnpackUnitVector(ReadUInt32(data, offset + 0x10)),
                        HasNormal = true,
                        Color = Vector4.One,
                        HasSkinData = true,
                        BoneIndex0 = palette0,
                        BoneIndex1 = influenceClass >= 2 ? palette1 : 0,
                        BoneIndex2 = influenceClass == 3 ? palette2 : 0,
                        BoneIndex3 = 0,
                        BoneWeight0 = weight0,
                        BoneWeight1 = weight1,
                        BoneWeight2 = weight2,
                        BoneWeight3 = 0f
                    };
                }

                cursor += count * VertexStride;
                batchCount++;
            }
        }

        if (batchCount != declaredBatches || produced != vertexCount)
        {
            throw new InvalidDataException(
                $"Later native skin consumed {batchCount}/{declaredBatches} batches " +
                $"and {produced}/{vertexCount} vertices");
        }

        return vertices;
    }

    /// <summary>
    ///     Strict attribute counterpart to <see cref="ApplyAttributes" />. Native
    ///     Any present attribute block must resolve exactly. The canonical all-zero
    ///     declaration with a null pointer is an authored no-attribute mesh, while
    ///     the two corpus-proven authored UV sentinel pairs map to zero. Any other
    ///     non-finite UV is malformed rather than silently weakening this exact path.
    ///     The colour lane is optional, but when it declares the corpus-proven
    ///     merged offset 32 it is retained as the native <c>0xAARRGGBB</c> word.
    /// </summary>
    internal static void ApplyExactXenSkinAttributes(
        byte[] data,
        int scene,
        int record,
        XbxVertex[] vertices)
    {
        var pointer = ReadUInt32(data, record + 0x40);
        var size = ReadUInt32(data, record + 0x4C);
        var stride = data[record + 0x5A];
        var uvDeclaration = data[record + 0x1A];
        var colorDeclaration = data[record + 0x1B];
        if (pointer == uint.MaxValue && size == 0 && stride == 0 &&
            uvDeclaration == 0 && colorDeclaration == 0)
        {
            return;
        }

        if (pointer is 0 or uint.MaxValue || size == 0 || size == BadFood)
        {
            throw new InvalidDataException("Later Xbox 360 skin attribute block is missing");
        }

        var uvOffset = uvDeclaration - PositionStreamSize;
        if (stride <= 0 || !AttributeFits(uvOffset, sizeof(ushort) * 2, stride))
        {
            throw new InvalidDataException("Later Xbox 360 skin UV0 declaration is invalid");
        }

        var hasColor = HasPackedColor(colorDeclaration, stride);

        if ((long)stride * vertices.Length != size)
        {
            throw new InvalidDataException(
                $"Later Xbox 360 skin attribute size {size} does not equal " +
                $"{vertices.Length} * {stride}");
        }

        var (_, start) = ResolveBlock(data, scene, pointer, null);
        RequireRange(data, start, size, "later Xbox 360 skin attribute stream");
        for (var i = 0; i < vertices.Length; i++)
        {
            var entry = checked((int)start + stride * i);
            if (!TryDecodeUv(data, entry + uvOffset, out var uv))
            {
                throw new InvalidDataException("Later Xbox 360 skin contains an unknown non-finite UV0 value");
            }

            vertices[i].TexCoord = uv;

            if (hasColor)
            {
                ApplyColor(data, entry, ref vertices[i]);
            }
        }
    }

    /// <summary>
    ///     Strict Project 8 PS3 counterpart to
    ///     <see cref="ApplyExactXenSkinAttributes" />. The declarations move to
    ///     +0x1E/+0x1F and the block pointer is a raw byte offset into the sibling
    ///     <c>.skiv.ps3</c>; offset zero is valid and must not be treated as null.
    /// </summary>
    internal static void ApplyExactPs3SkinAttributes(
        byte[] data,
        int record,
        XbxVertex[] vertices,
        byte[] vram)
    {
        ArgumentNullException.ThrowIfNull(vram);

        var pointer = ReadUInt32(data, record + 0x40);
        var size = ReadUInt32(data, record + 0x4C);
        var stride = data[record + 0x5A];
        var uvDeclaration = data[record + 0x1E];
        var colorDeclaration = data[record + 0x1F];
        if (pointer == uint.MaxValue && size == 0 && stride == 0 &&
            uvDeclaration == 0 && colorDeclaration == 0)
        {
            return;
        }

        if (pointer == uint.MaxValue || size == 0 || size == BadFood)
        {
            throw new InvalidDataException("Later PS3 skin attribute block is missing");
        }

        var uvOffset = uvDeclaration - PositionStreamSize;
        if (stride <= 0 || !AttributeFits(uvOffset, sizeof(ushort) * 2, stride))
        {
            throw new InvalidDataException("Later PS3 skin UV0 declaration is invalid");
        }

        var hasColor = HasPackedColor(colorDeclaration, stride);

        if ((long)stride * vertices.Length != size)
        {
            throw new InvalidDataException(
                $"Later PS3 skin attribute size {size} does not equal " +
                $"{vertices.Length} * {stride}");
        }

        RequireRange(vram, pointer, size, "later PS3 skin attribute stream");
        for (var i = 0; i < vertices.Length; i++)
        {
            var entry = checked((int)pointer + stride * i);
            if (!TryDecodeUv(vram, entry + uvOffset, out var uv))
            {
                throw new InvalidDataException("Later PS3 skin contains an unknown non-finite UV0 value");
            }

            vertices[i].TexCoord = uv;

            if (hasColor)
            {
                ApplyColor(vram, entry, ref vertices[i]);
            }
        }
    }

    private static XbxVertex[] ReadInline(byte[] data, int scene, int record, int vertexCount)
    {
        var block = ReadUInt32(data, record + 0x40);
        var byteSize = ReadUInt32(data, record + 0x4C);
        if (vertexCount <= 0 || block == uint.MaxValue || byteSize == 0 || byteSize == BadFood)
        {
            return [];
        }

        if (byteSize % (uint)vertexCount != 0)
        {
            return [];
        }

        var stride = (int)(byteSize / (uint)vertexCount);
        if (stride < 12)
        {
            return [];
        }

        var start = scene + block + BlockHeaderSize;
        if (start < 0 || byteSize > data.Length - start)
        {
            return [];
        }

        var vertices = new XbxVertex[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            vertices[i] = new XbxVertex
            {
                Position = ReadVec3(data, (int)start + stride * i),
                Color = Vector4.One
            };
        }

        return vertices;
    }

    /// <summary>
    ///     Walks the batch chain. Each batch after the first is introduced by a
    ///     16-byte header whose leading big-endian word is its vertex count, and the
    ///     chain sums exactly to <c>vertexCount</c> (78+78+550+550 = 1256) — which is
    ///     why reading contiguously is wrong for every skinned mesh. The normal is
    ///     the file's own, packed at +0x10.
    /// </summary>
    private static XbxVertex[] ReadBatched(byte[] data, int descriptor, int vertexCount)
    {
        if (vertexCount <= 0 || descriptor < 0 || descriptor + BufferDescriptorSize > data.Length)
        {
            return [];
        }

        var (countOffset, dataOffset) = DescriptorShape(data, descriptor);
        var vertices = new List<XbxVertex>(vertexCount);
        var cursor = descriptor + dataOffset;
        var batch = (int)ReadUInt32(data, descriptor + countOffset);

        while (vertices.Count < vertexCount && IsReadableBatch(data, cursor, batch))
        {
            var take = Math.Min(batch, vertexCount - vertices.Count);
            for (var i = 0; i < take; i++)
            {
                var vertex = cursor + VertexStride * i;
                vertices.Add(new XbxVertex
                {
                    Position = ReadVec3(data, vertex),
                    Normal = UnpackUnitVector(ReadUInt32(data, vertex + 0x10)),
                    HasNormal = true,
                    Color = Vector4.One
                });
            }

            cursor += batch * VertexStride;
            if (vertices.Count >= vertexCount || cursor + BatchHeaderSize > data.Length)
            {
                break;
            }

            batch = (int)ReadUInt32(data, cursor);
            cursor += BatchHeaderSize;
        }

        return vertices.Count == vertexCount ? vertices.ToArray() : [];
    }

    private static bool IsReadableBatch(byte[] data, int cursor, int batch)
    {
        if (batch <= 0 || batch > 0xFFFF || cursor < 0)
        {
            return false;
        }

        return (long)batch * VertexStride <= data.Length - cursor;
    }

    private static void RequireRange(byte[] data, long offset, long size, string what)
    {
        if (offset < 0 || size < 0 || offset > data.Length || size > data.Length - offset)
        {
            throw new InvalidDataException($"{what} lies outside the file");
        }
    }

    /// <summary>
    ///     The attribute block is a per-vertex stream in the +0x40 block, and the
    ///     record states everything needed to read it: the pointer at +0x40, the byte
    ///     size at +0x4C, and — critically — the STRIDE at +0x5A.
    ///     <para>
    ///         A fixed 16-byte entry is wrong: that holds for only 3,959 of 6,594
    ///         meshes (60%), whereas <c>stride * vertexCount == byteSize</c> holds for
    ///         6,565 (99.6%, the exceptions being stub records). Strides run 4 to 32
    ///         because a mesh carries one to seven UV sets. The layout is declared
    ///         too, in a merged address space where the 32-byte position stream
    ///         occupies 0..31. On Xbox 360 byte +0x1A is where UV set 0 begins and
    ///         byte +0x1B is the colour's offset. Project 8 PS3 carries the same two
    ///         merged offsets at +0x1E/+0x1F; its companion VRAM bytes match the
    ///         Xbox 360 twin. The first UV pair therefore sits at
    ///         <c>declaredOffset - 32</c> rather than at a fixed +4.
    ///     </para>
    ///     <para>
    ///         This runs only for the descriptor path. A descriptor-less mesh has
    ///         already consumed the +0x40 block as its interleaved vertex stream, and
    ///         its UV placement within that stride is not established.
    ///     </para>
    /// </summary>
    internal static void ApplyAttributes(
        byte[] data, int scene, int record, XbxVertex[] vertices, byte[]? vram)
    {
        if (ReadUInt32(data, record + 0x60) == uint.MaxValue)
        {
            return;
        }

        var pointer = ReadUInt32(data, record + 0x40);
        var size = ReadUInt32(data, record + 0x4C);
        if (pointer == uint.MaxValue || size == 0 || size == BadFood)
        {
            return;
        }

        int stride = data[record + 0x5A];
        var isPs3 = vram is not null;
        var uvOffset = data[record + (isPs3 ? 0x1E : 0x1A)] - PositionStreamSize;
        var colorDeclaration = data[record + (isPs3 ? 0x1F : 0x1B)];
        if (stride <= 0)
        {
            return;
        }

        var hasUv = AttributeFits(uvOffset, sizeof(ushort) * 2, stride);
        var hasColor = HasPackedColor(colorDeclaration, stride);
        if (!hasUv && !hasColor)
        {
            return;
        }

        if ((long)stride * vertices.Length != size)
        {
            return;
        }

        var (buffer, start) = ResolveBlock(data, scene, pointer, vram);
        if (start < 0 || size > buffer.Length - start)
        {
            return;
        }

        if (hasUv)
        {
            for (var i = 0; i < vertices.Length; i++)
            {
                var entry = checked((int)start + stride * i);
                if (TryDecodeUv(buffer, entry + uvOffset, out _))
                {
                    continue;
                }

                // The generic viewer is deliberately recoverable: an unknown
                // non-finite value suppresses UV0 for this mesh, while independent
                // attributes such as colour remain available.
                hasUv = false;
                break;
            }
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            var entry = checked((int)start + stride * i);
            if (hasUv)
            {
                _ = TryDecodeUv(buffer, entry + uvOffset, out var uv);
                vertices[i].TexCoord = uv;
            }

            if (hasColor)
            {
                ApplyColor(buffer, entry, ref vertices[i]);
            }
        }
    }

    private static bool AttributeFits(int offset, int size, int stride)
    {
        return offset >= 0 && size >= 0 && offset <= stride - size;
    }

    /// <summary>
    ///     Decodes one UV pair while recognizing the only two non-finite raw pairs
    ///     authored by the P8/PG corpus. <c>FFFF/FFFF</c> and <c>00FF/FFFF</c>
    ///     are missing-coordinate sentinels and map to zero. No broader NaN or
    ///     infinity family is accepted.
    /// </summary>
    private static bool TryDecodeUv(byte[] buffer, int offset, out Vector2 uv)
    {
        var rawU = ReadUInt16(buffer, offset);
        var rawV = ReadUInt16(buffer, offset + sizeof(ushort));
        if ((rawU == ushort.MaxValue && rawV == ushort.MaxValue) ||
            (rawU == 0x00FF && rawV == ushort.MaxValue))
        {
            uv = Vector2.Zero;
            return true;
        }

        var u = HalfToSingle(rawU);
        var v = HalfToSingle(rawV);
        uv = new Vector2(u, v);
        return float.IsFinite(u) && float.IsFinite(v);
    }

    /// <summary>
    ///     Accepts the corpus's sole proven colour declaration: merged offset 32,
    ///     or byte zero of the separate attribute entry. Declaration 28 denotes no
    ///     colour. Declaration 36 lands on UV half-floats in 15 P8 meshes, so mere
    ///     in-stride placement is not evidence for a second colour layout.
    /// </summary>
    private static bool HasPackedColor(int declaration, int stride)
    {
        return declaration == PositionStreamSize && AttributeFits(0, sizeof(uint), stride);
    }

    /// <summary>
    ///     Later attributes store their packed colour as big-endian
    ///     <c>0xAARRGGBB</c>. This later family uses ordinary 8-bit UNORM channels:
    ///     its ubiquitous <c>FFFFFFFF</c> is opaque white, unlike THAW's separate
    ///     BGRA /128 fixed-function path.
    /// </summary>
    private static void ApplyColor(byte[] buffer, int offset, ref XbxVertex vertex)
    {
        var alpha = buffer[offset];
        var red = buffer[offset + 1];
        var green = buffer[offset + 2];
        var blue = buffer[offset + 3];
        vertex.Color = new Vector4(red / 255f, green / 255f, blue / 255f, alpha / 255f);
        vertex.HasColor = true;
    }

    /// <summary>
    ///     Area-weighted vertex normals derived from the triangles, for the
    ///     descriptor-less layout only — there the vertex stride runs from 16 to 56
    ///     bytes and nothing but the position at +0x00 is established, so there is no
    ///     authored normal to read. Meshes on the descriptor path already carry the
    ///     file's own normals and are left alone.
    ///     <para>
    ///         Some normal is required either way: without one every vertex would
    ///         reach the glTF writer with the same substituted normal, so seam
    ///         vertices — which share a position and are distinguished in-game only by
    ///         bone weights we do not export — would merge and take their triangles
    ///         with them as degenerates.
    ///     </para>
    /// </summary>
    internal static void ComputeNormals(XbxVertex[] vertices, ushort[] indices)
    {
        if (vertices.Length == 0 || indices.Length < 3 || vertices[0].HasNormal)
        {
            return;
        }

        var sums = new Vector3[vertices.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a >= vertices.Length || b >= vertices.Length || c >= vertices.Length)
            {
                continue;
            }

            // Unnormalized cross product weights each face by twice its area.
            var face = Vector3.Cross(
                vertices[b].Position - vertices[a].Position,
                vertices[c].Position - vertices[a].Position);
            sums[a] += face;
            sums[b] += face;
            sums[c] += face;
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            if (sums[i].LengthSquared() <= 0)
            {
                continue;
            }

            vertices[i].Normal = Vector3.Normalize(sums[i]);
            vertices[i].HasNormal = true;
        }
    }
}

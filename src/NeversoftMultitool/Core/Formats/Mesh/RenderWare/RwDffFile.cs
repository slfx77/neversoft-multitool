using System.Numerics;
using Slfx77.Multitool.Media.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

using static RwChunkReader;

/// <summary>
///     Parses RenderWare 3.x DFF (Clump) files for 3D mesh extraction.
///     Used for THPS3 PS2 .SKN files (version 0x0310).
///     Standard non-native geometry format (vertices, normals, UVs, triangles in cross-platform layout).
/// </summary>
public static class RwDffFile
{
    // Geometry flags (used in flag checks during parsing)
    private const int GeometryTextured = 0x04;
    private const int GeometryPrelit = 0x08;

    public static RwDffClump Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    /// <summary>Parses the original compatibility geometry and adds conservative source evidence for optional static preview.</summary>
    /// <param name="data">The complete borrowed DFF bytes; this method does not mutate them.</param>
    /// <returns>The original target-zero clump plus observed morph counts and any unsupported preview declaration.</returns>
    /// <remarks>Unsupported preview metadata never rejects or changes a compatibility parse that previously succeeded.</remarks>
    public static RwDffClump Parse(byte[] data)
    {
        var offset = 0;
        var (type, size, version) = ReadChunkHeader(data, ref offset);
        if (type != RW_CLUMP)
        {
            throw new InvalidDataException($"Not an RW Clump (got 0x{type:X4})");
        }

        if (size > data.Length - (long)offset)
        {
            throw new InvalidDataException("RW Clump chunk exceeds the file length");
        }

        var clumpEnd = offset + (int)size;

        // Struct child: numAtomics
        if (!TryReadStruct(data, ref offset, clumpEnd, out _, out var structSize))
        {
            throw new InvalidDataException("Missing Clump Struct");
        }

        if (structSize < sizeof(int) || structSize > clumpEnd - offset)
        {
            throw new InvalidDataException("RW Clump Struct exceeds its parent chunk");
        }

        var declaredAtomicCount = BitConverter.ToInt32(data, offset);
        offset += (int)structSize;

        // Parse children
        RwFrame[]? frames = null;
        RwGeometry[]? geometries = null;
        var atomics = new List<RwAtomic>();
        string? nativePreviewUnsupportedReason = null;
        RwFreshPs2ClumpMetadata? freshMetadata = null;
        var sawClumpExtension = false;
        var exactFreshExtensionEnd = false;

        while (offset < clumpEnd && offset + 12 <= data.Length)
        {
            if (!TryReadAnyChunk(data, ref offset, clumpEnd, out var childType, out var childSize))
            {
                break;
            }

            var childEnd = offset + (int)childSize;
            var isKnownFinalExtension = version == 0x310 && childType == RW_EXTENSION && !sawClumpExtension &&
                BitConverter.ToUInt32(data, offset - 4) == 0x310 &&
                frames is not null && geometries is not null && atomics.Count == declaredAtomicCount && declaredAtomicCount > 0 &&
                childSize <= data.Length - (long)offset && childEnd == data.Length &&
                RwFreshPs2SourceMetadata.TryReadClump(data.AsSpan(offset, (int)childSize), out var finalMetadata) &&
                finalMetadata is { HasInactiveFrameCatalog: true, CatalogKey: not null };
            if (childSize > clumpEnd - (long)offset && !isKnownFinalExtension)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF clump child retains the compatibility viewer.";
            }
            if (childEnd < offset || childEnd > data.Length)
            {
                break;
            }

            switch (childType)
            {
                case RW_FRAME_LIST:
                    if (frames is not null)
                    {
                        nativePreviewUnsupportedReason ??= "Multiple DFF frame lists retain the compatibility viewer.";
                    }
                    frames = ParseFrameList(data, ref offset, childEnd, ref nativePreviewUnsupportedReason);
                    break;
                case RW_GEOMETRY_LIST:
                    if (geometries is not null)
                    {
                        nativePreviewUnsupportedReason ??= "Multiple DFF geometry lists retain the compatibility viewer.";
                    }
                    geometries = ParseGeometryList(data, ref offset, childEnd, version, ref nativePreviewUnsupportedReason);
                    break;
                case RW_ATOMIC:
                    var lastOriginalAtomic = version == 0x310 && BitConverter.ToUInt32(data, offset - 4) == 0x310 &&
                        !sawClumpExtension && frames != null && geometries != null && atomics.Count + 1 == declaredAtomicCount;
                    atomics.Add(ParseAtomic(data, ref offset, ref childEnd, lastOriginalAtomic, ref nativePreviewUnsupportedReason));
                    break;
                case RW_EXTENSION:
                    if (sawClumpExtension || !RwFreshPs2SourceMetadata.TryReadClump(data.AsSpan(offset, (int)childSize), out freshMetadata))
                    {
                        nativePreviewUnsupportedReason ??= "Duplicate or unsupported DFF clump plugins retain the compatibility viewer.";
                    }
                    sawClumpExtension = true;
                    exactFreshExtensionEnd = isKnownFinalExtension && childEnd >= clumpEnd;
                    break;
                default:
                    nativePreviewUnsupportedReason ??= $"DFF clump chunk 0x{childType:X8} requires the compatibility viewer.";
                    break;
            }

            offset = childEnd;
        }

        if (declaredAtomicCount != atomics.Count)
        {
            nativePreviewUnsupportedReason ??= "The DFF declared atomic count differs from the parsed source records.";
        }
        if (frames?.Any(static frame => frame?.AnimationData is not null) == true &&
            freshMetadata is not { HasInactiveFrameCatalog: true })
        {
            nativePreviewUnsupportedReason ??= "Stored DFF frame channels require the complete original inactive clump binding.";
        }
        return new RwDffClump
        {
            SourceLibraryId = version,
            FreshPs2Metadata = freshMetadata,
            NativePreviewUnsupportedReason = nativePreviewUnsupportedReason ??
                (offset != clumpEnd && !exactFreshExtensionEnd || frames is null || geometries is null || atomics.Count == 0
                    ? "Incomplete DFF source declarations retain the compatibility viewer." : null),
            Frames = frames ?? [],
            Geometries = geometries ?? [],
            Atomics = atomics.ToArray()
        };
    }

    /// <summary>Check if data starts with RW_CLUMP chunk type (0x0010).</summary>
    public static bool IsDffFile(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < 12)
        {
            return false;
        }

        return BitConverter.ToUInt32(data, 0) == RW_CLUMP;
    }

    /// <summary>Decodes frame records through Shared while retaining physical-prefix salvage and native-preview diagnostics.</summary>
    /// <param name="data">Source bytes that remain unchanged during parsing.</param>
    /// <param name="offset">The frame-list payload cursor, advanced by its declarations as in the compatibility reader.</param>
    /// <param name="endOffset">The declared frame-list boundary used for extension observation.</param>
    /// <param name="nativePreviewUnsupportedReason">Receives the first unsupported or incomplete declaration.</param>
    /// <returns>Owned frame values; physically incomplete records leave the existing default array tail.</returns>
    private static RwFrame[] ParseFrameList(byte[] data, ref int offset, int endOffset,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF frame list retains the compatibility viewer.";
            return [];
        }

        var numFrames = BitConverter.ToInt32(data, offset);
        if (structSize > endOffset - (long)offset || structSize > data.Length - (long)offset)
        {
            nativePreviewUnsupportedReason ??= "An out-of-range DFF frame header retains the compatibility viewer.";
        }
        if (numFrames <= 0 || numFrames > 10000)
        {
            nativePreviewUnsupportedReason ??= "An unsupported DFF frame count retains the compatibility viewer.";
            return [];
        }

        var frames = new RwFrame[numFrames];
        var pos = offset + 4; // skip numFrames

        for (var i = 0; i < numFrames; i++)
        {
            // 3×3 rotation matrix (9 floats) + position (3 floats) + parentIndex(i32) + flags(i32) = 56 bytes
            if (pos + 56 > data.Length)
            {
                nativePreviewUnsupportedReason ??= "Incomplete DFF frame data retains the compatibility viewer.";
                break;
            }

            RenderWareFrameReader.TryRead(data.AsSpan(pos, RenderWareFrameReader.RecordSize), out var frame);
            frames[i] = new RwFrame
            {
                LocalTransform = frame.Transform,
                ParentIndex = frame.ParentIndex,
                Flags = unchecked((int)frame.Flags)
            };

            pos += 56;
        }

        if ((long)pos != (long)offset + structSize)
        {
            nativePreviewUnsupportedReason ??= "The DFF frame data consumption differs from its declared struct extent.";
        }
        offset += (int)structSize;

        // Observe complete animation storage while preserving compatibility and native refusal.
        for (var i = 0; i < numFrames && offset < endOffset; i++)
        {
            if (!TryReadAnyChunk(data, ref offset, endOffset, out var childType, out var cs))
            {
                break;
            }

            nativePreviewUnsupportedReason ??= childType == RW_EXTENSION
                ? StaticPreviewExtensionReason(data, offset, cs, RW_FRAME_LIST, allowFreshFrameCatalog: true)
                : $"DFF frame chunk 0x{childType:X8} requires the compatibility viewer.";
            if (childType == RW_EXTENSION && frames[i] is { } frame && offset >= 0 &&
                cs <= endOffset - (long)offset && cs <= data.Length - (long)offset &&
                RwFrameAnimationReader.TryReadExtension(data.AsSpan(offset, (int)cs), out var animation))
            {
                frames[i] = new RwFrame
                {
                    LocalTransform = frame.LocalTransform,
                    ParentIndex = frame.ParentIndex,
                    Flags = frame.Flags,
                    AnimationData = animation
                };
            }
            if (cs > endOffset - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF frame extension retains the compatibility viewer.";
            }
            offset += (int)cs;
        }
        if (offset != endOffset)
        {
            nativePreviewUnsupportedReason ??= "Unobserved DFF frame declarations retain the compatibility viewer.";
        }

        return frames;
    }

    /// <summary>Parses geometry records once and carries source preview eligibility through the existing traversal.</summary>
    private static RwGeometry[] ParseGeometryList(byte[] data, ref int offset, int endOffset, uint version,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF geometry list retains the compatibility viewer.";
            return [];
        }
        if (structSize != sizeof(int))
        {
            nativePreviewUnsupportedReason ??= "The DFF geometry-list struct extent is not the supported count declaration.";
        }

        var numGeometries = BitConverter.ToInt32(data, offset);
        if (numGeometries <= 0 || numGeometries > 1000)
        {
            nativePreviewUnsupportedReason ??= "An unsupported DFF geometry count retains the compatibility viewer.";
            return [];
        }

        offset += (int)structSize;

        var geometries = new RwGeometry[numGeometries];
        for (var i = 0; i < numGeometries && offset < endOffset; i++)
        {
            if (!TryReadAnyChunk(data, ref offset, endOffset, out var gType, out var gSize))
            {
                break;
            }

            var geomEnd = offset + (int)gSize;
            if (gSize > endOffset - (long)offset || gSize > data.Length - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF geometry retains the compatibility viewer.";
            }
            if (gType == RW_GEOMETRY)
            {
                geometries[i] = ParseGeometry(data, ref offset, geomEnd, version, ref nativePreviewUnsupportedReason);
            }
            else
            {
                nativePreviewUnsupportedReason ??= $"DFF geometry-list chunk 0x{gType:X8} requires the compatibility viewer.";
            }

            offset = geomEnd;
        }

        nativePreviewUnsupportedReason ??= StaticPreviewRemainingChildrenReason(data, offset, endOffset, RW_GEOMETRY_LIST);
        return geometries;
    }

    /// <summary>Retains the declared morph count while preserving the original target-zero geometry parser.</summary>
    private static RwGeometry ParseGeometry(byte[] data, ref int offset, int endOffset, uint version,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "Unobserved DFF geometry retains the compatibility viewer.";
            return EmptyGeometry();
        }

        var pos = offset;
        if (structSize > endOffset - (long)offset || structSize > data.Length - (long)offset)
        {
            nativePreviewUnsupportedReason ??= "An out-of-range DFF geometry header retains the compatibility viewer.";
        }
        var flags = BitConverter.ToUInt16(data, pos);
        var texCountField = BitConverter.ToUInt16(data, pos + 2);
        var numTriangles = BitConverter.ToInt32(data, pos + 4);
        var numVertices = BitConverter.ToInt32(data, pos + 8);
        var numMorphTargets = BitConverter.ToInt32(data, pos + 12);
        pos += 16;

        // For version < 0x34000, UV count comes from flags, not texCountField
        int numUvSets = texCountField;
        if (version < 0x34000)
        {
            numUvSets = (flags & GeometryTextured) != 0 ? 1 : 0;
        }
        if (numUvSets > 1 || (texCountField & 0x0100) != 0)
        {
            nativePreviewUnsupportedReason ??= "DFF multiple UV sets or native geometry requires the compatibility viewer.";
        }

        // Surface properties (ambient, specular, diffuse) for version < 0x34000
        if (version < 0x34000)
        {
            pos += 12;
        }

        var prefixLayout = new RenderWareGeometryPrefixLayout(version < 0x34000,
            (flags & GeometryPrelit) != 0, numUvSets);
        RwVertexColor[]? colors = null;
        Vector2[]? uvs = null;
        RwTriangle[] triangles;
        // Preserve physical-prefix recovery even when the declared STRUCT or parent ends earlier.
        if (RenderWareGeometryPrefixReader.TryRead(data.AsSpan(offset), prefixLayout, out var prefix))
        {
            if (prefix.Layout.HasColors)
            {
                colors = new RwVertexColor[prefix.VertexCount];
                for (var i = 0; i < colors.Length; i++)
                {
                    var color = prefix.GetColorRgba(i);
                    colors[i] = new RwVertexColor((byte)(color & 0xFF), (byte)((color >> 8) & 0xFF),
                        (byte)((color >> 16) & 0xFF), (byte)(color >> 24));
                }
            }
            if (numUvSets > 0)
            {
                uvs = new Vector2[prefix.VertexCount];
                for (var i = 0; i < uvs.Length; i++)
                {
                    uvs[i] = prefix.GetUv(0, i);
                }
            }
            triangles = new RwTriangle[prefix.TriangleCount];
            for (var i = 0; i < triangles.Length; i++)
            {
                var triangle = prefix.GetTriangle(i);
                triangles[i] = new RwTriangle(triangle.V0, triangle.V1, triangle.V2, triangle.MaterialIndex);
            }
            pos = offset + prefix.PrefixByteLength;
        }
        else
        {
            (colors, uvs, triangles) = ParseIncompleteGeometryPrefix(data, ref pos, flags,
                numVertices, numTriangles, numUvSets);
        }

        // Morph targets — read first target for positions and normals
        Vector3[] vertices = [];
        Vector3[]? normals = null;
        var boundingSphere = Vector4.Zero;

        for (var mt = 0; mt < numMorphTargets; mt++)
        {
            if (pos + 24 > data.Length)
            {
                break;
            }

            var hasPhysicalHeader = pos >= 0 && pos <= data.Length - RenderWareGeometryMorphReader.HeaderSize;
            if (mt == 0 && hasPhysicalHeader &&
                RenderWareGeometryMorphReader.TryRead(data.AsSpan(pos), numVertices, out var morph))
            {
                boundingSphere = morph.Header.BoundingSphere;
                if (morph.HasPositions)
                {
                    vertices = new Vector3[numVertices];
                    for (var i = 0; i < vertices.Length; i++)
                    {
                        vertices[i] = morph.GetPosition(i);
                    }
                }
                if (morph.HasNormals)
                {
                    normals = new Vector3[numVertices];
                    for (var i = 0; i < normals.Length; i++)
                    {
                        normals[i] = morph.GetNormal(i);
                    }
                }
                pos += morph.ByteLength;
                continue;
            }

            RenderWareGeometryMorphHeader header;
            if (hasPhysicalHeader)
            {
                _ = RenderWareGeometryMorphReader.TryReadHeader(data.AsSpan(pos), out header);
            }
            else
            {
                // An unchecked legacy skip can wrap the cursor. Preserve its original BitConverter exception.
                header = new RenderWareGeometryMorphHeader(new Vector4(
                    BitConverter.ToSingle(data, pos), BitConverter.ToSingle(data, pos + 4),
                    BitConverter.ToSingle(data, pos + 8), BitConverter.ToSingle(data, pos + 12)),
                    BitConverter.ToInt32(data, pos + 16), BitConverter.ToInt32(data, pos + 20));
            }
            var hasVerts = header.PositionsPresence != 0;
            var hasNorms = header.NormalsPresence != 0;
            pos += RenderWareGeometryMorphReader.HeaderSize;

            if (mt == 0)
            {
                boundingSphere = header.BoundingSphere;
            }

            // Incomplete target zero retains the original allocations, partial reads and throwing behavior.
            // Later targets retain unchecked skips even when their declared arrays are not physically present.
            if (hasVerts)
            {
                if (mt == 0)
                {
                    vertices = new Vector3[numVertices];
                    for (var i = 0; i < numVertices; i++)
                    {
                        vertices[i] = new Vector3(
                            BitConverter.ToSingle(data, pos),
                            BitConverter.ToSingle(data, pos + 4),
                            BitConverter.ToSingle(data, pos + 8));
                        pos += 12;
                    }
                }
                else
                {
                    pos += numVertices * 12; // skip additional morph targets
                }
            }

            if (hasNorms)
            {
                if (mt == 0)
                {
                    normals = new Vector3[numVertices];
                    for (var i = 0; i < numVertices; i++)
                    {
                        normals[i] = new Vector3(
                            BitConverter.ToSingle(data, pos),
                            BitConverter.ToSingle(data, pos + 4),
                            BitConverter.ToSingle(data, pos + 8));
                        pos += 12;
                    }
                }
                else
                {
                    pos += numVertices * 12;
                }
            }
        }

        if ((long)pos != (long)offset + structSize)
        {
            nativePreviewUnsupportedReason ??= "The DFF geometry data consumption differs from its declared struct extent.";
        }
        offset += (int)structSize;

        // MaterialList child
        RwMaterial[] materials = [];
        RwBinMesh? binMesh = null;
        RwNeversoftGeometryData? neversoft = null;
        var hasMaterialList = false;
        var hasGeometryExtension = false;
        while (offset < endOffset && offset + 12 <= data.Length)
        {
            if (!TryReadAnyChunk(data, ref offset, endOffset, out var childType, out var childSize))
            {
                break;
            }

            var childEnd = offset + (int)childSize;
            if (childSize > endOffset - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF geometry child retains the compatibility viewer.";
            }
            if (childType == RW_MATERIAL_LIST)
            {
                if (hasMaterialList)
                {
                    nativePreviewUnsupportedReason ??= "Multiple DFF material lists retain the compatibility viewer.";
                }
                hasMaterialList = true;
                materials = RwDffDataSections.ParseMaterialList(data, ref offset, childEnd, out var materialReason);
                nativePreviewUnsupportedReason ??= materialReason;
            }
            else if (childType == RW_EXTENSION)
            {
                if (hasGeometryExtension)
                {
                    nativePreviewUnsupportedReason ??= "Multiple DFF geometry extensions retain the compatibility viewer.";
                }
                hasGeometryExtension = true;
                if (childSize <= endOffset - (long)offset)
                {
                    var extensionReason = RwGeometryBinMeshReader.Read(data, offset, childSize, ref binMesh, ref neversoft);
                    nativePreviewUnsupportedReason ??= extensionReason;
                }
            }
            else
            {
                nativePreviewUnsupportedReason ??= $"DFF geometry chunk 0x{childType:X8} requires the compatibility viewer.";
            }

            offset = childEnd;
        }

        if (offset != endOffset)
        {
            nativePreviewUnsupportedReason ??= "Unobserved DFF geometry children retain the compatibility viewer.";
        }
        return new RwGeometry
        {
            SourceMorphTargetCount = numMorphTargets,
            SourceBinMesh = binMesh,
            NeversoftGeometry = neversoft,
            Flags = flags,
            Vertices = vertices,
            Normals = normals,
            UVs = uvs,
            Colors = colors,
            Triangles = triangles,
            Materials = materials,
            BoundingSphere = boundingSphere
        };
    }

    /// <summary>Preserves the original physical-byte salvage when a complete geometry prefix cannot be read.</summary>
    /// <param name="data">The complete physical DFF bytes, including any bytes beyond the declared STRUCT.</param>
    /// <param name="pos">The channel cursor after the header and optional surface properties; advanced as before.</param>
    /// <param name="flags">The original lower sixteen geometry flag bits.</param>
    /// <param name="numVertices">The original signed vertex count used for channel allocation.</param>
    /// <param name="numTriangles">The original signed triangle count used for allocation.</param>
    /// <param name="numUvSets">The UV count selected by the existing raw-version policy.</param>
    /// <returns>Owned color, first-UV and triangle arrays, retaining null channels and unread default slots.</returns>
    /// <remarks>
    /// Keeps the original allocation order and cursor arithmetic. Only complete physically available
    /// records advance the cursor; additional UV sets still advance by their full declared size.
    /// </remarks>
    private static (RwVertexColor[]? Colors, Vector2[]? Uvs, RwTriangle[] Triangles) ParseIncompleteGeometryPrefix(
        byte[] data, ref int pos, int flags, int numVertices, int numTriangles, int numUvSets)
    {
        // Prelit vertex colors
        RwVertexColor[]? colors = null;
        if ((flags & GeometryPrelit) != 0)
        {
            colors = new RwVertexColor[numVertices];
            for (var i = 0; i < numVertices && pos + 4 <= data.Length; i++)
            {
                colors[i] = new RwVertexColor(data[pos], data[pos + 1], data[pos + 2], data[pos + 3]);
                pos += 4;
            }
        }

        // UV coordinates (only first set used)
        Vector2[]? uvs = null;
        if (numUvSets > 0)
        {
            uvs = new Vector2[numVertices];
            for (var i = 0; i < numVertices && pos + 8 <= data.Length; i++)
            {
                var u = BitConverter.ToSingle(data, pos);
                var v = BitConverter.ToSingle(data, pos + 4);
                uvs[i] = new Vector2(u, v);
                pos += 8;
            }

            // Skip additional UV sets beyond the first
            for (var set = 1; set < numUvSets; set++)
            {
                pos += numVertices * 8;
            }
        }

        // Triangles: (v2:u16, v1:u16, matId:u16, v3:u16) = 8 bytes each
        var triangles = new RwTriangle[numTriangles];
        for (var i = 0; i < numTriangles && pos + 8 <= data.Length; i++)
        {
            var v2 = BitConverter.ToUInt16(data, pos);
            var v1 = BitConverter.ToUInt16(data, pos + 2);
            var matId = BitConverter.ToUInt16(data, pos + 4);
            var v3 = BitConverter.ToUInt16(data, pos + 6);
            var vertex0 = v1;
            var vertex1 = v2;
            var vertex2 = v3;
            triangles[i] = new RwTriangle(vertex0, vertex1, vertex2, matId);
            pos += 8;
        }
        return (colors, uvs, triangles);
    }

    /// <summary>Parses original atomic/skin data and separately marks unsupported static-preview plugins.</summary>
    private static RwAtomic ParseAtomic(byte[] data, ref int offset, ref int endOffset, bool lastOriginalAtomic,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF atomic retains the compatibility viewer.";
            return new RwAtomic { FrameIndex = 0, GeometryIndex = 0, Flags = 0 };
        }
        if (structSize != 4 * sizeof(int) || structSize > endOffset - (long)offset || structSize > data.Length - (long)offset)
        {
            nativePreviewUnsupportedReason ??= "The DFF atomic struct extent is not the supported source declaration.";
        }

        var frameIndex = BitConverter.ToInt32(data, offset);
        var geomIndex = BitConverter.ToInt32(data, offset + 4);
        var flags = BitConverter.ToInt32(data, offset + 8);
        offset += (int)structSize;

        // Scan Extension child for Skin PLG (0x0116)
        RwSkinData? skinData = null;
        var seenPlugins = new HashSet<uint>();
        if (TryReadChunk(data, ref offset, endOffset, RW_EXTENSION, out var extSize))
        {
            var countedDefault = lastOriginalAtomic && structSize == 16 && BitConverter.ToUInt32(data, offset - 4) == 0x310 &&
                extSize == endOffset - (long)offset && RwFreshPs2SourceMetadata.HasCountedDefaultAtomic(data.AsSpan(offset), extSize);
            if (countedDefault)
            {
                extSize -= RwFreshPs2SourceMetadata.DefaultAtomicLengthDifference;
                endOffset -= RwFreshPs2SourceMetadata.DefaultAtomicLengthDifference;
            }
            var extEnd = offset + (int)extSize;
            if (extSize > endOffset - (long)offset || extSize > data.Length - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An incomplete DFF atomic extension retains the compatibility viewer.";
            }
            while (offset < extEnd && offset + 12 <= data.Length)
            {
                if (!TryReadAnyChunk(data, ref offset, extEnd, out var plgType, out var plgSize))
                {
                    break;
                }
                if (countedDefault && plgType == 0x0294AF01)
                    plgSize -= RwFreshPs2SourceMetadata.DefaultAtomicLengthDifference;
                if (!seenPlugins.Add(plgType) || plgSize > extEnd - (long)offset || plgSize > data.Length - (long)offset)
                {
                    nativePreviewUnsupportedReason ??= "Duplicate or incomplete DFF atomic plugins retain the compatibility viewer.";
                    if (plgSize > extEnd - (long)offset || plgSize > data.Length - (long)offset)
                    {
                        break;
                    }
                }

                if (plgType == RW_SKIN_PLG)
                {
                    if (skinData is not null)
                    {
                        nativePreviewUnsupportedReason ??= "Multiple DFF skin plugins retain the compatibility viewer.";
                    }
                    skinData = RwDffDataSections.ParseSkinPlg(data, offset, (int)plgSize);
                    if (skinData is null || 8L + skinData.NumVertices * 20L + skinData.NumBones * 76L != plgSize)
                    {
                        nativePreviewUnsupportedReason ??= "An incomplete or extended DFF skin plugin retains the compatibility viewer.";
                    }
                }
                else if (!RwFreshPs2SourceMetadata.IsDefaultAtomic(plgType, BitConverter.ToUInt32(data, offset - 4),
                    data.AsSpan(offset, (int)plgSize)))
                {
                    nativePreviewUnsupportedReason ??= $"DFF atomic plugin 0x{plgType:X8} requires the compatibility viewer.";
                }

                offset += (int)plgSize;
            }
            if (offset != extEnd)
            {
                nativePreviewUnsupportedReason ??= "An incomplete DFF atomic plugin retains the compatibility viewer.";
            }
        }

        nativePreviewUnsupportedReason ??= StaticPreviewRemainingChildrenReason(data, offset, endOffset, RW_ATOMIC);
        return new RwAtomic
        {
            FrameIndex = frameIndex,
            GeometryIndex = geomIndex,
            Flags = flags,
            SkinData = skinData
        };
    }

    /// <summary>Observes plugin headers in an already located extension without decoding or changing compatibility data.</summary>
    /// <param name="data">The original borrowed DFF bytes.</param>
    /// <param name="offset">The extension payload offset.</param>
    /// <param name="size">The declared extension payload size.</param>
    /// <param name="owner">The enclosing RenderWare chunk kind, restricting otherwise benign metadata to its domain.</param>
    /// <returns>The first unrepresented declaration, or null for empty or supported static metadata.</returns>
    /// <remarks>
    /// Frame names and HAnim identity/hierarchy metadata do not animate an unskinned static clump: retained frame
    /// transforms remain authoritative. Geometry BinMesh declarations are retained and matched separately; this
    /// generic observer still refuses topology in other owner domains, effects and unknown plugins. No payload is synthesized.
    /// </remarks>
    internal static string? StaticPreviewExtensionReason(byte[] data, int offset, uint size, uint owner,
        bool allowFreshFrameCatalog = false)
    {
        if (offset < 0 || size > data.Length - (long)offset)
        {
            return "An incomplete DFF extension retains the compatibility viewer.";
        }
        var end = offset + (int)size;
        var frameCatalog = allowFreshFrameCatalog && owner == RW_FRAME_LIST &&
            RwFrameAnimationReader.TryReadExtension(data.AsSpan(offset, (int)size), out var animation) &&
            RwFreshPs2SourceMetadata.IsFrameCatalog(animation!);
        while (offset < end)
        {
            if (!TryReadAnyChunk(data, ref offset, end, out var pluginType, out var pluginSize) ||
                pluginSize > end - (long)offset)
            {
                return "An incomplete DFF plugin retains the compatibility viewer.";
            }
            var supportedMetadata = owner == RW_FRAME_LIST &&
                (pluginType == 0x0253F2FE || pluginType == 0x011E && pluginSize >= 12 || pluginType == 0x108 && frameCatalog);
            if (pluginType == RW_NS_MATERIAL_PLG)
            {
                var library = BitConverter.ToUInt32(data, offset - 4);
                var payload = data.AsSpan(offset, (int)pluginSize);
                supportedMetadata = owner == RW_MATERIAL
                    ? RwNeversoftMaterialPayload.TryReadNative(payload, library, out _, out _)
                    : owner == RW_TEXTURE && RwDffNeversoftObservation.TryTexture(payload, library, out _);
            }
            if (!supportedMetadata)
            {
                return $"DFF plugin 0x{pluginType:X8} in chunk 0x{owner:X4} requires the compatibility viewer.";
            }
            offset += (int)pluginSize;
        }
        return null;
    }

    /// <summary>Observes otherwise skipped trailing child headers, preserving the compatibility parser's own cursor.</summary>
    /// <param name="data">The original borrowed bytes.</param>
    /// <param name="offset">The start of the trailing children.</param>
    /// <param name="end">The original enclosing chunk limit.</param>
    /// <param name="owner">The enclosing chunk kind used to admit only domain-specific metadata.</param>
    /// <returns>The first unsupported declaration, or null for an empty/supported remainder.</returns>
    internal static string? StaticPreviewRemainingChildrenReason(byte[] data, int offset, int end, uint owner)
    {
        if (offset < 0 || end < offset || end > data.Length)
        {
            return "Incomplete DFF source children retain the compatibility viewer.";
        }
        while (offset < end)
        {
            if (!TryReadAnyChunk(data, ref offset, end, out var childType, out var size) || size > end - (long)offset)
            {
                return "An incomplete DFF source child retains the compatibility viewer.";
            }
            if (childType != RW_EXTENSION)
            {
                return $"DFF chunk 0x{childType:X8} in chunk 0x{owner:X4} requires the compatibility viewer.";
            }
            var reason = StaticPreviewExtensionReason(data, offset, size, owner);
            if (reason is not null)
            {
                return reason;
            }
            offset += (int)size;
        }
        return null;
    }

    private static RwGeometry EmptyGeometry()
    {
        return new RwGeometry
        {
            Flags = 0,
            Vertices = [],
            Normals = null,
            UVs = null,
            Colors = null,
            Triangles = [],
            Materials = [],
            BoundingSphere = Vector4.Zero
        };
    }
}

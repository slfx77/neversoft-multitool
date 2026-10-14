using System.Buffers.Binary;
using System.Numerics;
using Slfx77.Multitool.Media.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

using static RwChunkReader;

/// <summary>
///     Parses RenderWare 3.x World (BSP) files for level geometry extraction.
///     Used for THPS3 PS2 level BSP files (version 0x0310).
///     Structure: World(0x0B) → MaterialList(0x08) + BSP tree of PlaneSection(0x0A) / AtomicSection(0x09).
/// </summary>
public static class RwBspFile
{
    // World format flags
    private const int WorldTextured = 0x04;
    private const int WorldPrelit = 0x08;
    private const int WorldNormals = 0x10;
    private const int WorldTextured2 = 0x80;

    /// <summary>Reads a file and extracts its supported WORLD geometry and materials.</summary>
    /// <param name="filePath">The BSP file path.</param>
    /// <returns>Owned geometry with the original world declarations.</returns>
    /// <exception cref="IOException">Reading the file fails.</exception>
    /// <exception cref="InvalidDataException">The required WORLD header or STRUCT is invalid.</exception>
    public static RwBspWorld Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    /// <summary>Extracts the complete usable prefix of a legacy WORLD while retaining existing game admission rules.</summary>
    /// <param name="data">Source bytes that remain unchanged during parsing.</param>
    /// <returns>Independently owned geometry and materials; malformed trailing branches may be omitted.</returns>
    /// <exception cref="InvalidDataException">The required WORLD header or STRUCT is invalid.</exception>
    public static RwBspWorld Parse(byte[] data)
    {
        if (data.Length < 12)
        {
            throw new InvalidDataException("RW World header is truncated");
        }

        var offset = 0;
        var (type, size, _) = ReadChunkHeader(data, ref offset);
        if (type != RW_WORLD)
        {
            throw new InvalidDataException($"Not an RW World (got 0x{type:X4})");
        }

        // Some shipped worlds over-declare the outer container while still carrying a
        // complete, usable prefix. Preserve that salvage behavior, but never let the
        // declared extent move child parsing beyond the physical buffer.
        var worldEnd = (int)Math.Min(offset + size, data.Length);

        // World STRUCT: 52 bytes for version 0x0310
        if (!TryReadStruct(data, ref offset, worldEnd, out _, out var structSize))
        {
            throw new InvalidDataException("Missing World Struct");
        }

        var structStart = offset;
        if (structSize < 52)
        {
            throw new InvalidDataException(
                $"World Struct is {structSize} bytes; expected at least 52");
        }

        if (structSize > worldEnd - structStart)
        {
            throw new InvalidDataException(
                $"World Struct declares {structSize} bytes beyond the World payload");
        }

        RenderWareWorldHeaderReader.TryReadLegacy(data.AsSpan(structStart, (int)structSize), out var worldHeader);
        var numTriangles = worldHeader.TriangleCount;
        var numVertices = worldHeader.VertexCount;
        var formatFlags = unchecked((int)worldHeader.FormatFlags);

        offset = structStart + (int)structSize;

        // Parse children: MaterialList + BSP tree
        RwMaterial[] materials = [];
        var sections = new List<RwBspSection>();

        while (offset < worldEnd && offset + 12 <= data.Length)
        {
            if (!TryReadAnyChunk(data, ref offset, worldEnd, out var childType, out var childSize))
            {
                break;
            }

            var childEndLong = offset + childSize;
            if (childEndLong > worldEnd || childEndLong > data.Length)
            {
                break;
            }

            var childEnd = (int)childEndLong;

            switch (childType)
            {
                case RW_MATERIAL_LIST:
                    materials = ParseMaterialList(data, ref offset, childEnd);
                    break;
                case RW_PLANE_SECTION:
                    CollectAtomicSections(data, offset, childEnd, formatFlags, sections);
                    break;
                case RW_ATOMIC_SECTION:
                    var section = ParseAtomicSection(data, offset, childEnd, formatFlags);
                    if (section != null)
                    {
                        sections.Add(section);
                    }

                    break;
            }

            offset = childEnd;
        }

        return new RwBspWorld
        {
            FormatFlags = formatFlags,
            TotalTriangles = numTriangles,
            TotalVertices = numVertices,
            Materials = materials,
            Sections = sections.ToArray()
        };
    }

    /// <summary>Check if data starts with RW_WORLD chunk type (0x000B).</summary>
    public static bool IsBspFile(byte[] data)
    {
        if (data.Length < 12)
        {
            return false;
        }

        return BitConverter.ToUInt32(data, 0) == RW_WORLD;
    }

    /// <summary>Collects bounded atomic payloads through the shared iterative plane traversal.</summary>
    /// <param name="data">The unchanged source bytes.</param>
    /// <param name="offset">The plane payload start.</param>
    /// <param name="endOffset">The exclusive plane boundary.</param>
    /// <param name="formatFlags">World flags used to interpret each sector's channels.</param>
    /// <param name="sections">Receives the application's admitted, independently owned geometry.</param>
    private static void CollectAtomicSections(byte[] data, int offset, int endOffset,
        int formatFlags, List<RwBspSection> sections)
    {
        RenderWareWorldTreeReader.VisitAtomicSections(data, offset, endOffset, (start, end) =>
        {
            var section = ParseAtomicSection(data, start, end, formatFlags);
            if (section != null)
            {
                sections.Add(section);
            }
        });
    }

    /// <summary>
    ///     Parse an AtomicSection's STRUCT to extract geometry data.
    ///     Layout: header(44B: matBase+tris+verts+bbox+reserved) + positions(N×12) +
    ///     normals(N×4 if NORMALS) + colors(N×4 if PRELIT) + UV0(N×8) +
    ///     UV1(N×8 if TEXTURED2) + triangles(M×8).
    /// </summary>
    /// <param name="data">The unchanged source bytes.</param>
    /// <param name="offset">The atomic payload start.</param>
    /// <param name="endOffset">The exclusive atomic boundary.</param>
    /// <param name="formatFlags">The world channel flags.</param>
    /// <returns>Owned admitted geometry, or null for an incomplete or unsupported sector.</returns>
    private static RwBspSection? ParseAtomicSection(byte[] data, int offset, int endOffset,
        int formatFlags)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            return null;
        }

        var structStart = offset;
        if (structSize < 44 || structSize > endOffset - structStart)
        {
            return null;
        }

        var uvSetCount = (formatFlags & WorldTextured) != 0 ? 1 : 0;
        if ((formatFlags & WorldTextured2) != 0)
        {
            uvSetCount = 2;
        }

        var layout = new RenderWareWorldSectorLayout((formatFlags & WorldNormals) != 0,
            (formatFlags & WorldPrelit) != 0, uvSetCount);
        if (!RenderWareWorldSectorReader.TryRead(data.AsSpan(structStart, (int)structSize), layout, out var sector) ||
            sector.VertexCount is <= 0 or > 100000 || sector.TriangleCount > 200000)
        {
            return null;
        }

        var numVertices = sector.VertexCount;
        var numTriangles = sector.TriangleCount;
        var structEnd = structStart + (int)structSize;
        var vertices = new Vector3[numVertices];
        Vector3[]? normals = layout.HasPackedNormals ? new Vector3[numVertices] : null;
        RwVertexColor[]? colors = layout.HasColors ? new RwVertexColor[numVertices] : null;
        Vector2[]? uvs = layout.UvSetCount > 0 ? new Vector2[numVertices] : null;
        for (var i = 0; i < numVertices; i++)
        {
            vertices[i] = sector.GetPosition(i);
            if (normals != null)
            {
                var packed = sector.GetPackedNormal(i);
                var normal = new Vector3(packed.X / 127f, packed.Y / 127f, packed.Z / 127f);
                var length = normal.Length();
                normals[i] = length > 0.001f ? normal / length : Vector3.UnitY;
            }

            if (colors != null)
            {
                var rgba = sector.GetColor(i);
                colors[i] = new RwVertexColor((byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)(rgba >> 24));
            }

            if (uvs != null)
            {
                // The existing NMT model stores UV0; Shared retains every declared set for richer adapters.
                uvs[i] = sector.GetUv(0, i);
            }
        }

        var triangles = new RwTriangle[numTriangles];
        for (var i = 0; i < numTriangles; i++)
        {
            var triangle = sector.GetTriangle(i);
            triangles[i] = new RwTriangle(triangle.V0, triangle.V1, triangle.V2, triangle.MaterialIndex);
        }

        // Each THPS3 atomic sector carries a Neversoft extension whose first
        // four bytes are payload version 6, immediately followed by one u16
        // collision flag for every triangle in the sector. Additional bytes
        // after that exact count are separate sector metadata and deliberately
        // stay opaque. Keep ordinary BSP rendering tolerant, but expose flags
        // only when one unique, fully bounded version-6 payload proves the
        // triangle-order join.
        var triangleCollisionFlags = ParseTriangleCollisionFlags(
            data, structEnd, endOffset, numTriangles);

        return new RwBspSection
        {
            MatListWindowBase = sector.MaterialBase,
            Vertices = vertices,
            Normals = normals,
            Colors = colors,
            UVs = uvs,
            Triangles = triangles,
            TriangleCollisionFlags = triangleCollisionFlags
        };
    }

    private static ushort[] ParseTriangleCollisionFlags(
        byte[] data,
        int offset,
        int endOffset,
        int triangleCount)
    {
        if (triangleCount < 0 || triangleCount > (int.MaxValue - sizeof(uint)) / sizeof(ushort))
        {
            return [];
        }

        var requiredPayloadBytes = sizeof(uint) + triangleCount * sizeof(ushort);
        ushort[]? result = null;

        while (offset < endOffset)
        {
            if (!TryReadAnyChunk(data, ref offset, endOffset, out var type, out var size))
            {
                return [];
            }

            var chunkEndLong = offset + size;
            if (chunkEndLong > endOffset || chunkEndLong > data.Length)
            {
                return [];
            }

            var chunkEnd = (int)chunkEndLong;

            if (type == RW_EXTENSION)
            {
                var pluginOffset = offset;
                while (pluginOffset < chunkEnd)
                {
                    if (!TryReadAnyChunk(
                            data, ref pluginOffset, chunkEnd,
                            out var pluginType, out var pluginSize))
                    {
                        return [];
                    }

                    var pluginEndLong = pluginOffset + pluginSize;
                    if (pluginEndLong > chunkEnd || pluginEndLong > data.Length)
                    {
                        return [];
                    }

                    var pluginEnd = (int)pluginEndLong;

                    if (pluginType == RW_NS_MATERIAL_PLG
                        && pluginSize >= requiredPayloadBytes
                        && BinaryPrimitives.ReadUInt32LittleEndian(
                            data.AsSpan(pluginOffset, sizeof(uint))) == 6)
                    {
                        // More than one matching payload would make ownership
                        // ambiguous, so do not silently take first or last.
                        if (result != null)
                        {
                            return [];
                        }

                        result = new ushort[triangleCount];
                        var flagsOffset = pluginOffset + sizeof(uint);
                        for (var i = 0; i < result.Length; i++)
                        {
                            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(
                                data.AsSpan(flagsOffset + i * sizeof(ushort), sizeof(ushort)));
                        }
                    }

                    pluginOffset = pluginEnd;
                }
            }

            offset = chunkEnd;
        }

        return result ?? [];
    }

    /// <summary>
    ///     Parse the shared MaterialList from the World chunk.
    ///     Reuses the same material/texture parsing logic as DFF files.
    /// </summary>
    private static RwMaterial[] ParseMaterialList(byte[] data, ref int offset, int endOffset)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            return [];
        }

        var numMaterials = BitConverter.ToInt32(data, offset);
        if (numMaterials <= 0 || numMaterials > 2000)
        {
            return [];
        }

        // Skip material indices array (numMaterials × i32, all -1 for World)
        offset += (int)structSize;

        var materials = new List<RwMaterial>(numMaterials);
        for (var i = 0; i < numMaterials && offset < endOffset; i++)
        {
            if (!TryReadAnyChunk(data, ref offset, endOffset, out var mType, out var mSize))
            {
                break;
            }

            var matEnd = offset + (int)mSize;
            if (matEnd > data.Length)
            {
                break;
            }

            if (mType == RW_MATERIAL)
            {
                materials.Add(ParseMaterial(data, ref offset, matEnd, Math.Min(matEnd, endOffset)));
            }

            offset = matEnd;
        }

        return materials.ToArray();
    }

    /// <summary>Parses legacy material fields while limiting blend observations to the enclosing material list.</summary>
    /// <param name="data">The borrowed world bytes.</param>
    /// <param name="offset">The existing material cursor, advanced through its header and texture.</param>
    /// <param name="endOffset">The declared material boundary used by compatibility parsing.</param>
    /// <param name="observationEnd">The material boundary intersected with its enclosing material list.</param>
    /// <returns>The parsed material, including blend fields only from bounded declarations.</returns>
    private static RwMaterial ParseMaterial(byte[] data, ref int offset, int endOffset, int observationEnd)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            return DefaultMaterial();
        }

        var pos = offset;
        pos += 4; // flags
        var r = data[pos];
        var g = data[pos + 1];
        var b = data[pos + 2];
        var a = data[pos + 3];
        pos += 4;
        pos += 4; // unused
        var isTextured = BitConverter.ToInt32(data, pos) != 0;
        pos += 4;
        var ambient = BitConverter.ToSingle(data, pos);
        pos += 4;
        var specular = BitConverter.ToSingle(data, pos);
        pos += 4;
        var diffuse = BitConverter.ToSingle(data, pos);

        offset += (int)structSize;

        string? textureName = null;
        string? maskName = null;

        if (isTextured)
        {
            while (offset < endOffset && offset + 12 <= data.Length)
            {
                if (!TryReadAnyChunk(data, ref offset, endOffset, out var childType, out var childSize))
                {
                    break;
                }

                var childEnd = offset + (int)childSize;
                if (childType == RW_TEXTURE)
                {
                    (textureName, maskName) = ParseTexture(data, ref offset, childEnd);
                    offset = childEnd;
                    break;
                }

                offset = childEnd;
            }
        }

        RwNeversoftMaterialPayload.ReadFirstExtension(data, offset, observationEnd, out var gsAlpha, out var gsAlphaFix);

        return new RwMaterial
        {
            R = r,
            G = g,
            B = b,
            A = a,
            TextureName = textureName,
            MaskName = maskName,
            Ambient = ambient,
            Specular = specular,
            Diffuse = diffuse,
            GsAlpha = gsAlpha,
            GsAlphaFix = gsAlphaFix
        };
    }

    private static (string? name, string? mask) ParseTexture(byte[] data, ref int offset, int endOffset)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            return (null, null);
        }

        offset += (int)structSize;

        string? name = null;
        if (TryReadChunk(data, ref offset, endOffset, RW_STRING, out var nameSize))
        {
            name = ReadNullTerminatedString(data, offset, (int)nameSize);
            offset += (int)nameSize;
        }

        string? mask = null;
        if (TryReadChunk(data, ref offset, endOffset, RW_STRING, out var maskSize))
        {
            mask = ReadNullTerminatedString(data, offset, (int)maskSize);
            if (string.IsNullOrEmpty(mask))
            {
                mask = null;
            }

            offset += (int)maskSize;
        }

        return (name, mask);
    }

    private static RwMaterial DefaultMaterial()
    {
        return new RwMaterial
        {
            R = 255,
            G = 255,
            B = 255,
            A = 255,
            TextureName = null,
            MaskName = null
        };
    }
}

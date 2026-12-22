// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     The levels, models and skins of Disney's Extreme Skate Adventure for the GameCube. They are laid out like the scenes of
///     THPS4 on Windows, with the numbers in the byte order of the console and with the vertices in the form that it draws. The
///     loader of these files is still in the source of Underground, commented out (<c>p_nxsector.cpp</c>, <c>material.cpp</c>).
/// </summary>
internal static class DisneyNgcSceneFile
{
    private const string Format = "GameCube scene";
    private const uint Version = 1;
    private const uint HasTexCoords = 1u << 0;
    private const uint HasColors = 1u << 1;
    private const uint HasNormals = 1u << 2;
    private const uint HasWeights = 1u << 4;
    private const uint HasColorWibbles = 1u << 11;
    private const uint IsBillboard = 0x00800000;

    private const float NormalScale = 1f / 16384f;

    // The console draws a vertex with twice its colour. Half of the full brightness changes nothing.
    private const float ColorScale = 2f / 255f;
    private const float Neutral = 0.5f;

    /// <summary>Whether a file begins as these scenes do.</summary>
    /// <param name="data">The file, or its beginning.</param>
    internal static bool IsScene(ReadOnlySpan<byte> data) =>
        data.Length >= 16 && BinaryPrimitives.ReadUInt32BigEndian(data) == Version &&
        BinaryPrimitives.ReadUInt32BigEndian(data[4..]) == Version && BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == Version;

    /// <summary>Reads a scene.</summary>
    /// <param name="data">The file.</param>
    /// <exception cref="InvalidDataException">The file does not have this layout from its first to its last byte.</exception>
    internal static XbxScene Parse(byte[] data)
    {
        if (!IsScene(data))
        {
            throw new InvalidDataException($"The {Format} does not have version (1,1,1).");
        }

        var reader = new Thps4PcSceneReader(data, true, Format);
        reader.Skip(12, "version");
        var materials = new XbxMaterial[reader.ReadNonZeroCount("material count", 100, 8)];
        for (var i = 0; i < materials.Length; i++)
        {
            materials[i] = ReadMaterial(reader, $"material {i}");
        }

        var known = materials.Select(static material => material.Checksum).ToHashSet();
        var sectors = new XbxSector[reader.ReadNonZeroCount("sector count", 64, 4)];
        var byBone = new Dictionary<int, uint>();
        for (var i = 0; i < sectors.Length; i++)
        {
            sectors[i] = ReadSector(reader, $"sector {i}", known);
            if (sectors[i].BoneIndex >= 0 && !byBone.TryAdd(sectors[i].BoneIndex, sectors[i].Checksum))
            {
                throw new InvalidDataException($"The {Format} has two sectors for bone {sectors[i].BoneIndex}.");
            }
        }

        var links = Thps4PcDatSceneFile.ReadHierarchy(reader, byBone);
        reader.RequireEnd("hierarchy");
        return new XbxScene { Materials = materials, Sectors = sectors, Links = links, ApplyHierarchyTransforms = links.Length > 0 };
    }

    private static XbxMaterial ReadMaterial(Thps4PcSceneReader reader, string label)
    {
        var checksum = reader.ReadUInt32($"{label} checksum");
        var passCount = reader.ReadUInt32($"{label} pass count");
        var cutoff = reader.ReadUInt32($"{label} alpha cutoff");
        if (passCount is 0 or > Thps4PcDatSceneFile.MaxPasses || cutoff > byte.MaxValue)
        {
            throw new InvalidDataException($"The {Format}'s {label} has {passCount} passes and alpha cutoff {cutoff}.");
        }

        var sorted = ReadFlag(reader, $"{label} sorted flag");
        var drawOrder = reader.ReadFiniteSingle($"{label} draw order");
        var singleSided = ReadFlag(reader, $"{label} single-sided flag");
        var passes = new XbxPass[passCount];
        var first = Vector3.Zero;
        for (var pass = 0; pass < passes.Length; pass++)
        {
            passes[pass] = ReadPass(reader, $"{label} pass {pass}", pass == 0, ref first);
        }

        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = passes.Length,
            AlphaCutoff = (int)cutoff,
            HasNoAlphaTest = cutoff == 0,
            Sorted = sorted,
            DrawOrder = drawOrder,
            SingleSided = singleSided,
            NoBfc = !singleSided,
            Passes = passes
        };
    }

    private static XbxPass ReadPass(Thps4PcSceneReader reader, string label, bool isFirst, ref Vector3 first)
    {
        var texture = reader.ReadUInt32($"{label} texture checksum");
        var flags = reader.ReadUInt32($"{label} flags");
        var fixedAlpha = reader.ReadUInt32($"{label} fixed alpha");
        var blendMode = reader.ReadUInt32($"{label} blend mode");
        var addressU = reader.ReadUInt32($"{label} U addressing");
        var addressV = reader.ReadUInt32($"{label} V addressing");
        var color = reader.ReadVector3($"{label} color");
        reader.Skip(24, $"{label} lighting");
        if ((flags & XbxMaterialFlags.UvWibble) != 0)
        {
            reader.Skip(32, $"{label} UV wibble");
        }

        if (isFirst && (flags & XbxMaterialFlags.VcWibble) != 0)
        {
            for (var left = reader.ReadCount($"{label} color wibble count", 8); left > 0; left--)
            {
                var keys = reader.ReadCount($"{label} color wibble key count", 8, 4);
                reader.Skip(4 + keys * 8L, $"{label} color wibble");
            }
        }

        if ((flags & XbxMaterialFlags.PassTextureAnimates) != 0)
        {
            var keys = reader.ReadCount($"{label} animated texture key count", 8, 12);
            reader.Skip(12 + keys * 8L, $"{label} animated texture");
        }

        reader.Skip(16, $"{label} mip settings");

        // The vertices have the first pass's color in theirs already. The game draws the others with theirs in relation to it.
        if (isFirst)
        {
            first = Vector3.Max(color, new Vector3(1f / 255f));
        }

        return new XbxPass
        {
            TextureChecksum = texture,
            Flags = flags,
            HasColor = true,
            Color = isFirst ? new Vector3(Neutral) : Vector3.Min(color / first * Neutral, Vector3.One),
            BlendMode = blendMode,
            FixedAlpha = fixedAlpha,
            UAddressing = XbxPass.AddressMode(addressU),
            VAddressing = XbxPass.AddressMode(addressV)
        };
    }

    private static XbxSector ReadSector(Thps4PcSceneReader reader, string label, HashSet<uint> materials)
    {
        var checksum = reader.ReadUInt32($"{label} checksum");
        var bone = reader.ReadInt32($"{label} bone index");
        var flags = reader.ReadUInt32($"{label} flags");
        var meshCount = reader.ReadNonZeroCount($"{label} mesh count", 28, 48);
        if (bone is < -1 or > sbyte.MaxValue)
        {
            throw new InvalidDataException($"The {Format}'s {label} has bone index {bone}.");
        }

        var low = reader.ReadVector3($"{label} bounding-box minimum");
        var high = reader.ReadVector3($"{label} bounding-box maximum");
        var center = reader.ReadVector3($"{label} bounding-sphere center");
        var radius = reader.ReadFiniteSingle($"{label} bounding-sphere radius");
        if ((flags & IsBillboard) != 0)
        {
            reader.Skip(40, $"{label} billboard");
        }

        var count = reader.ReadNonZeroCount($"{label} vertex count", 12, meshCount * 28L);
        var stride = reader.ReadUInt32($"{label} vertex stride");
        var vertices = new XbxVertex[count];
        if ((flags & HasWeights) != 0)
        {
            ReadWeighted(reader, vertices, label);
        }
        else
        {
            ReadPlain(reader, vertices, (flags & HasNormals) != 0, label);
        }

        var others = (flags & HasTexCoords) != 0 ? ReadTexCoords(reader, vertices, label) : [];
        if ((flags & HasColors) != 0)
        {
            for (var i = 0; i < vertices.Length; i++)
            {
                var color = new Vector3(reader.ReadByte("red"), reader.ReadByte("green"), reader.ReadByte("blue")) * ColorScale;
                vertices[i].Color = new Vector4(color, reader.ReadByte("alpha") / 255f);
                vertices[i].HasColor = true;
            }
        }

        if ((flags & HasColorWibbles) != 0)
        {
            reader.Skip(count, $"{label} color wibbles");
        }

        var meshes = new XbxMesh[meshCount];
        for (var i = 0; i < meshes.Length; i++)
        {
            meshes[i] = ReadMesh(reader, vertices, others, materials, $"{label} mesh {i}");
        }

        return new XbxSector
        {
            Checksum = checksum,
            BoneIndex = bone,
            Flags = unchecked((int)flags),
            BboxMin = low,
            BboxMax = high,
            BsphereCenter = center,
            BsphereRadius = radius,
            Meshes = meshes,
            SourceVertexCount = count,
            SourceVertexStride = stride,
            SourceUvSetCount = (flags & HasTexCoords) != 0 ? others.Length + 1 : 0
        };
    }

    private static void ReadPlain(Thps4PcSceneReader reader, XbxVertex[] vertices, bool hasNormals, string label)
    {
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i].Position = reader.ReadVector3($"{label} position");
        }

        for (var i = 0; hasNormals && i < vertices.Length; i++)
        {
            var normal = new Vector3(reader.ReadInt16("normal X"), reader.ReadInt16("normal Y"), reader.ReadInt16("normal Z"));
            vertices[i].Normal = normal * NormalScale;
            vertices[i].HasNormal = true;
        }
    }

    // The vertices are in groups that move with the same two bones. A second list has the further bones of some of them.
    private static void ReadWeighted(Thps4PcSceneReader reader, XbxVertex[] vertices, string label)
    {
        var next = 0;
        for (var end = ReadListEnd(reader, label); reader.Remaining > end;)
        {
            var (count, bones) = ReadGroup(reader, vertices.Length - next, label);
            for (var i = next; i < next + count; i++)
            {
                vertices[i].Position = reader.ReadVector3($"{label} position");
                vertices[i].Normal = reader.ReadVector3($"{label} normal");
                vertices[i].HasNormal = true;
                vertices[i].HasSkinData = true;
                vertices[i].BoneIndex0 = (int)(bones & byte.MaxValue);
                vertices[i].BoneIndex1 = (int)(bones >> 8 & byte.MaxValue);
            }

            for (var i = next; i < next + count; i++)
            {
                vertices[i].BoneWeight0 = reader.ReadFiniteSingle($"{label} weight");
                vertices[i].BoneWeight1 = reader.ReadFiniteSingle($"{label} weight");
            }

            next += count;
        }

        if (next != vertices.Length)
        {
            throw new InvalidDataException($"The {Format}'s {label} has {next} vertices in groups, not {vertices.Length}.");
        }

        for (var end = ReadListEnd(reader, label); reader.Remaining > end;)
        {
            var (count, bone) = ReadGroup(reader, vertices.Length, label);

            // The same positions and normals again.
            reader.Skip(count * 24L, $"{label} added vertices");
            var weights = new float[count];
            for (var i = 0; i < count; i++)
            {
                weights[i] = reader.ReadFiniteSingle($"{label} added weight");
            }

            foreach (var weight in weights)
            {
                AddBone(vertices, reader.ReadUInt16($"{label} added vertex"), (int)bone, weight, label);
            }

            reader.Skip(count % 2 * 2, $"{label} added padding");
        }
    }

    // Each list says how many bytes it has and how many groups.
    private static long ReadListEnd(Thps4PcSceneReader reader, string label)
    {
        var size = reader.ReadUInt32($"{label} weighted size");
        reader.Skip(4, $"{label} weighted groups");
        return size <= reader.Remaining
            ? reader.Remaining - size
            : throw new InvalidDataException($"The {Format}'s {label} has a list of vertices that is longer than the file.");
    }

    private static (int Count, uint Bones) ReadGroup(Thps4PcSceneReader reader, int most, string label)
    {
        var count = reader.ReadNonZeroCount($"{label} weighted vertex count", 24);
        return count <= most
            ? (count, reader.ReadUInt32($"{label} bones"))
            : throw new InvalidDataException($"The {Format}'s {label} has a group of {count} vertices where {most} can be.");
    }

    private static void AddBone(XbxVertex[] vertices, int at, int bone, float weight, string label)
    {
        if (at >= vertices.Length)
        {
            throw new InvalidDataException($"The {Format}'s {label} has a bone for vertex {at} of {vertices.Length}.");
        }

        ref var vertex = ref vertices[at];
        if (vertex.BoneWeight2 == 0f)
        {
            (vertex.BoneIndex2, vertex.BoneWeight2) = (bone, weight);
        }
        else if (vertex.BoneWeight3 == 0f)
        {
            (vertex.BoneIndex3, vertex.BoneWeight3) = (bone, weight);
        }
        else
        {
            throw new InvalidDataException($"The {Format}'s {label} has more than four bones for vertex {at}.");
        }
    }

    private static Vector2[][] ReadTexCoords(Thps4PcSceneReader reader, XbxVertex[] vertices, string label)
    {
        var sets = reader.ReadCount($"{label} UV-set count", vertices.Length * 8L);
        if (sets is 0 or > Thps4PcDatSceneFile.MaxPasses)
        {
            throw new InvalidDataException($"The {Format}'s {label} has {sets} UV sets.");
        }

        var others = new Vector2[sets - 1][];
        for (var set = 0; set < others.Length; set++)
        {
            others[set] = new Vector2[vertices.Length];
        }

        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i].TexCoord = reader.ReadSanitizedVector2($"{label} UV");
            foreach (var other in others)
            {
                other[i] = reader.ReadSanitizedVector2($"{label} UV");
            }
        }

        return others;
    }

    private static XbxMesh ReadMesh(
        Thps4PcSceneReader reader, XbxVertex[] vertices, Vector2[][] others, HashSet<uint> materials, string label)
    {
        var material = reader.ReadUInt32($"{label} material checksum");
        var flags = reader.ReadUInt32($"{label} flags");
        var center = reader.ReadVector3($"{label} bounding-sphere center");
        var radius = reader.ReadFiniteSingle($"{label} bounding-sphere radius");
        if (!materials.Contains(material))
        {
            throw new InvalidDataException($"The {Format}'s {label} has a material that is not there: 0x{material:X8}.");
        }

        var words = new ushort[reader.ReadNonZeroCount($"{label} index count", 2)];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = reader.ReadUInt16($"{label} index");
        }

        var (used, indices, sets) = Thps4PcMeshVertexPool.Compact(vertices, Triangles(words, vertices.Length, label), others);
        return new XbxMesh
        {
            BsphereCenter = center,
            BsphereRadius = radius,
            MeshFlags = flags,
            MaterialChecksum = material,
            Vertices = used,
            ExtraTexCoords = sets,
            FaceIndices = indices,
            IsPreTriangulated = true
        };
    }

    // Strips, each behind the number of its vertices. A zero ends them.
    private static ushort[] Triangles(ushort[] words, int vertexCount, string label)
    {
        var triangles = new List<ushort>(words.Length * 3);
        var at = 0;
        while (at < words.Length && words[at] != 0)
        {
            int start = at + 1, end = start + words[at];
            if (end >= words.Length || words.AsSpan(start, end - start).ContainsAnyExceptInRange((ushort)0, (ushort)(vertexCount - 1)))
            {
                throw new InvalidDataException($"The {Format}'s {label} has a strip that goes beyond its vertices.");
            }

            for (var i = start + 2; i < end; i++)
            {
                var (a, b, c) = (i - start) % 2 == 0 ? (words[i - 2], words[i - 1], words[i]) : (words[i - 1], words[i - 2], words[i]);
                if (a != b && b != c && a != c)
                {
                    triangles.AddRange([a, b, c]);
                }
            }

            at = end;
        }

        return at == words.Length - 1
            ? [.. triangles]
            : throw new InvalidDataException($"The {Format}'s {label} has strips that do not end with its list.");
    }

    private static bool ReadFlag(Thps4PcSceneReader reader, string field) => reader.ReadUInt32(field) switch
    {
        0 => false,
        1 => true,
        var value => throw new InvalidDataException($"The {Format}'s {field} is {value}.")
    };
}

using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Strict parser for the delimiter-free scene names used by Aspyr's THPS4
///     PC port: <c>*skin.dat</c>, <c>*mdl.dat</c>, and <c>*scn.dat</c>.
/// </summary>
/// <remarks>
///     These files begin with the same (1,1,1) version triple as later Xbox/PC
///     scenes, but their records are an earlier, incompatible layout. Vertices
///     are planar arrays shared by every mesh in a sector, and the final
///     hierarchy is an array of 80-byte <c>CHierarchyObject</c> records. Since
///     <c>.dat</c> is generic, routing is allowed only after this parser consumes
///     the complete payload and validates all cross-references.
/// </remarks>
public static class Thps4PcDatSceneFile
{
    public const string SkinSuffix = "skin.dat";
    public const string ModelSuffix = "mdl.dat";
    public const string SceneSuffix = "scn.dat";

    private const uint Version = 1;

    // The Xbox game of Disney's Extreme Skate Adventure also stores which bones each sector uses.
    private const uint BoneRangeMeshVersion = 2;
    internal const int MaxPasses = 4;
    private const uint SectorHasTexCoords = 1u << 0;
    private const uint SectorHasColors = 1u << 1;
    private const uint SectorHasNormals = 1u << 2;
    private const uint SectorHasWeights = 1u << 4;
    private const uint SectorHasColorWibbles = 1u << 11;
    private const uint SectorHasBillboard = 0x00800000;

    /// <summary>
    ///     True only for the three delimiter-free THPS4 PC spellings, whole or cut to 30 characters.
    ///     A bare asset-kind name has no stem, a dotted compound name belongs to a different format
    ///     namespace, and a cut that could be another kind (<c>x.s</c>, <c>x.sk</c>) is left out.
    /// </summary>
    public static bool IsCandidateFileName(string fileName)
    {
        return Thps4PcDatName.NamesOnly(fileName, "skin")
               || Thps4PcDatName.NamesOnly(fileName, "mdl")
               || Thps4PcDatName.NamesOnly(fileName, "scn");
    }

    /// <summary>Matches the delimiter-free skin name used by the Windows port.</summary>
    public static bool IsSkinFileName(string fileName) => Thps4PcDatName.NamesOnly(fileName, "skin");

    public static XbxScene Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    internal static XbxScene Parse(string meshPath, Thps4PcCasOutfit outfit, string casPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Parse(File.ReadAllBytes(meshPath), outfit.Bind(casPath), token);
    }

    public static XbxScene Parse(byte[] data) => Parse(data, null, default);

    /// <summary>Whether a file begins as a scene of Disney's Extreme Skate Adventure for the Xbox does.</summary>
    internal static bool IsDisneyXbox(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Version &&
        BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == BoneRangeMeshVersion &&
        BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == Version;

    /// <summary>Reads a skin without the triangles that other parts of an outfit hide.</summary>
    internal static XbxScene Parse(byte[] data, Thps4PcCasBinding? removals, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(data);
        var reader = new Thps4PcSceneReader(data);

        var materialVersion = reader.ReadUInt32("material version");
        var meshVersion = reader.ReadUInt32("mesh version");
        var vertexVersion = reader.ReadUInt32("vertex version");
        if (materialVersion != Version || meshVersion is not (Version or BoneRangeMeshVersion) || vertexVersion != Version)
        {
            throw new InvalidDataException(
                $"Unexpected THPS4 PC scene version ({materialVersion},{meshVersion},{vertexVersion}); " +
                "expected (1,1,1) or (1,2,1)");
        }

        var materialCount = reader.ReadNonZeroCount(
            "material count", 112, 8);
        var materials = new XbxMaterial[materialCount];
        var materialChecksums = new HashSet<uint>();
        for (var i = 0; i < materials.Length; i++)
        {
            materials[i] = Thps4PcSceneMaterials.Read(reader, i);
            if (!materialChecksums.Add(materials[i].Checksum))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene material {i} duplicates checksum 0x{materials[i].Checksum:X8}");
            }
        }

        var sectorCount = reader.ReadNonZeroCount(
            "sector count", 64, 4);
        var sectors = new XbxSector[sectorCount];
        var sectorChecksums = new HashSet<uint>();
        var sectorsByBone = new Dictionary<int, uint>();
        for (var i = 0; i < sectors.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var sector = ReadSector(reader, i, meshVersion == BoneRangeMeshVersion, materialChecksums, removals, token);
            sectors[i] = sector;
            if (!sectorChecksums.Add(sector.Checksum))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene sector {i} duplicates checksum 0x{sector.Checksum:X8}");
            }

            if (sector.BoneIndex >= 0 && !sectorsByBone.TryAdd(sector.BoneIndex, sector.Checksum))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene sector {i} duplicates bone index {sector.BoneIndex}");
            }
        }

        var links = ReadHierarchy(reader, sectorsByBone);
        reader.RequireEnd("THPS4 PC scene hierarchy");
        removals?.Complete();

        return new XbxScene
        {
            Materials = materials,
            Sectors = sectors,
            Links = links,
            ApplyHierarchyTransforms = links.Length > 0
        };
    }

    public static bool TryParse(byte[] data, out XbxScene? scene, out string? error)
    {
        try
        {
            scene = Parse(data);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException)
        {
            scene = null;
            error = ex.Message;
            return false;
        }
    }

    private static XbxSector ReadSector(
        Thps4PcSceneReader reader,
        int sectorIndex,
        bool hasBoneRange,
        HashSet<uint> materialChecksums,
        Thps4PcCasBinding? removals,
        CancellationToken token)
    {
        var label = $"sector {sectorIndex}";
        var checksum = reader.ReadUInt32($"{label} checksum");
        var boneIndex = reader.ReadInt32($"{label} bone index");
        if (boneIndex < -1 || boneIndex > sbyte.MaxValue)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene {label} has invalid hierarchy bone index {boneIndex}");
        }

        var flags = reader.ReadUInt32($"{label} flags");
        var meshCount = reader.ReadNonZeroCount(
            $"{label} mesh count", 12, 48);
        var bboxMin = reader.ReadVector3($"{label} bounding-box minimum");
        var bboxMax = reader.ReadVector3($"{label} bounding-box maximum");
        var sphereCenter = reader.ReadVector3($"{label} bounding-sphere center");
        var sphereRadius = reader.ReadFiniteSingle($"{label} bounding-sphere radius");
        if (sphereRadius < 0f)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene {label} has negative bounding-sphere radius {sphereRadius}");
        }

        if ((flags & SectorHasBillboard) != 0)
        {
            var billboardType = reader.ReadUInt32($"{label} billboard type");
            if (billboardType is not (1 or 2))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene {label} has unknown billboard type {billboardType}");
            }

            reader.ReadVector3($"{label} billboard origin");
            reader.ReadVector3($"{label} billboard pivot");
            reader.ReadVector3($"{label} billboard axis");
        }

        if (hasBoneRange)
        {
            // The lowest and the highest bone. Those of a level hold what was in memory.
            reader.Skip(8, $"{label} bone range");
        }

        var vertexCount = reader.ReadNonZeroCount(
            $"{label} vertex count", 12, (long)meshCount * 12 + 4);
        var serializedStride = reader.ReadUInt32($"{label} vertex stride");
        if (serializedStride == 0 || serializedStride > 1024 || (serializedStride & 3) != 0)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene {label} has invalid vertex stride {serializedStride}");
        }

        var vertices = new XbxVertex[vertexCount];
        for (var vertex = 0; vertex < vertices.Length; vertex++)
        {
            vertices[vertex].Position = reader.ReadVector3($"{label} vertex {vertex} position");
        }

        if ((flags & SectorHasNormals) != 0)
        {
            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                vertices[vertex].Normal = reader.ReadVector3($"{label} vertex {vertex} normal");
                vertices[vertex].HasNormal = true;
            }
        }

        if ((flags & SectorHasWeights) != 0)
        {
            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                var w0 = reader.ReadFiniteSingle($"{label} vertex {vertex} weight 0");
                var w1 = reader.ReadFiniteSingle($"{label} vertex {vertex} weight 1");
                var w2 = reader.ReadFiniteSingle($"{label} vertex {vertex} weight 2");
                var w3 = reader.ReadFiniteSingle($"{label} vertex {vertex} weight 3");
                if (w0 < 0f || w1 < 0f || w2 < 0f || w3 < 0f)
                {
                    throw new InvalidDataException(
                        $"THPS4 PC scene {label} vertex {vertex} has a negative skin weight");
                }

                vertices[vertex].BoneWeight0 = w0;
                vertices[vertex].BoneWeight1 = w1;
                vertices[vertex].BoneWeight2 = w2;
                vertices[vertex].BoneWeight3 = w3;
                vertices[vertex].HasSkinData = w0 + w1 + w2 + w3 > 0f;
            }

            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                vertices[vertex].BoneIndex0 = reader.ReadUInt16($"{label} vertex {vertex} bone 0");
                vertices[vertex].BoneIndex1 = reader.ReadUInt16($"{label} vertex {vertex} bone 1");
                vertices[vertex].BoneIndex2 = reader.ReadUInt16($"{label} vertex {vertex} bone 2");
                vertices[vertex].BoneIndex3 = reader.ReadUInt16($"{label} vertex {vertex} bone 3");
            }
        }

        var uvSetCount = 0;
        Vector2[][] extraTexCoords = [];
        if ((flags & SectorHasTexCoords) != 0)
        {
            uvSetCount = reader.ReadNonZeroCount(
                $"{label} UV-set count", (long)vertexCount * 8);
            if (uvSetCount > MaxPasses)
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene {label} has unsupported UV-set count {uvSetCount}");
            }

            extraTexCoords = new Vector2[uvSetCount - 1][];
            for (var set = 0; set < extraTexCoords.Length; set++)
            {
                extraTexCoords[set] = new Vector2[vertices.Length];
            }
            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                for (var uvSet = 0; uvSet < uvSetCount; uvSet++)
                {
                    // Shipped THPS4 PC data leaves some UV slots as NaN (even
                    // in set zero). The original importer accepts those raw
                    // slots; normalize them to zero so the portable IR/glTF
                    // remains finite while retaining exact stream framing.
                    var uv = reader.ReadSanitizedVector2($"{label} vertex {vertex} UV set {uvSet}");
                    if (uvSet == 0)
                    {
                        vertices[vertex].TexCoord = uv;
                    }
                    else
                    {
                        extraTexCoords[uvSet - 1][vertex] = uv;
                    }
                }
            }
        }

        if ((flags & SectorHasColors) != 0)
        {
            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                var blue = reader.ReadByte($"{label} vertex {vertex} blue");
                var green = reader.ReadByte($"{label} vertex {vertex} green");
                var red = reader.ReadByte($"{label} vertex {vertex} red");
                var alpha = reader.ReadByte($"{label} vertex {vertex} alpha");
                vertices[vertex].Color = new Vector4(
                    red / 255f,
                    green / 255f,
                    blue / 255f,
                    alpha / 128f);
                vertices[vertex].HasColor = true;
            }
        }

        if ((flags & SectorHasColorWibbles) != 0)
        {
            reader.Skip(vertexCount, $"{label} vertex-color wibble indices");
        }

        var meshes = new XbxMesh[meshCount];
        for (var meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            var meshFlags = reader.ReadUInt32($"{label} mesh {meshIndex} flags");
            var materialChecksum = reader.ReadUInt32($"{label} mesh {meshIndex} material checksum");
            if (!materialChecksums.Contains(materialChecksum))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene {label} mesh {meshIndex} references missing material " +
                    $"0x{materialChecksum:X8}");
            }

            var indexCount = reader.ReadNonZeroCount(
                $"{label} mesh {meshIndex} index count", 2);
            var sourceIndices = new ushort[indexCount];
            for (var index = 0; index < sourceIndices.Length; index++)
            {
                sourceIndices[index] = reader.ReadUInt16($"{label} mesh {meshIndex} index {index}");
                if (sourceIndices[index] >= vertices.Length)
                {
                    throw new InvalidDataException(
                        $"THPS4 PC scene {label} mesh {meshIndex} references vertex " +
                        $"{sourceIndices[index]}, but only {vertices.Length} vertices exist");
                }
            }

            if (removals != null) sourceIndices = removals.Apply((uint)meshIndex, sourceIndices, token);
            var (meshVertices, meshIndices, meshUvs) = Thps4PcMeshVertexPool.Compact(vertices, sourceIndices, extraTexCoords);
            meshes[meshIndex] = new XbxMesh
            {
                BsphereCenter = sphereCenter,
                BsphereRadius = sphereRadius,
                BboxMin = bboxMin,
                BboxMax = bboxMax,
                MeshFlags = meshFlags,
                MaterialChecksum = materialChecksum,
                Vertices = meshVertices,
                ExtraTexCoords = meshUvs,
                FaceIndices = meshIndices,
                IsPreTriangulated = false
            };
        }

        return new XbxSector
        {
            Checksum = checksum,
            BoneIndex = boneIndex,
            Flags = unchecked((int)flags),
            BboxMin = bboxMin,
            BboxMax = bboxMax,
            BsphereCenter = sphereCenter,
            BsphereRadius = sphereRadius,
            Meshes = meshes,
            SourceVertexCount = vertexCount,
            SourceVertexStride = serializedStride,
            SourceUvSetCount = uvSetCount
        };
    }

    internal static XbxLink[] ReadHierarchy(Thps4PcSceneReader reader, Dictionary<int, uint> sectorsByBone)
    {
        var countRaw = reader.ReadUInt32("hierarchy object count");
        if (countRaw > int.MaxValue)
        {
            throw new InvalidDataException($"THPS4 PC scene hierarchy count {countRaw} is too large");
        }

        var count = (int)countRaw;
        var requiredBytes = (long)count * 80;
        if (reader.Remaining != requiredBytes)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene hierarchy declares {count} objects ({requiredBytes} bytes), " +
                $"but {reader.Remaining} bytes remain");
        }

        var links = new XbxLink[count];
        var checksums = new HashSet<uint>();
        var boneIndices = new HashSet<sbyte>();
        for (var i = 0; i < links.Length; i++)
        {
            var checksum = reader.ReadUInt32($"hierarchy object {i} checksum");
            var parentChecksum = reader.ReadUInt32($"hierarchy object {i} parent checksum");
            var parentIndex = reader.ReadInt16($"hierarchy object {i} parent index");
            var boneIndex = reader.ReadSByte($"hierarchy object {i} bone index");
            var pad8 = reader.ReadByte($"hierarchy object {i} byte padding");
            var pad32 = reader.ReadUInt32($"hierarchy object {i} word padding");
            if (pad8 != 0 || pad32 != 0)
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene hierarchy object {i} has nonzero padding");
            }

            if (!checksums.Add(checksum))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene hierarchy object {i} duplicates checksum 0x{checksum:X8}");
            }

            if (boneIndex < 0 || !boneIndices.Add(boneIndex))
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene hierarchy object {i} has invalid or duplicate bone index {boneIndex}");
            }

            if (!sectorsByBone.TryGetValue(boneIndex, out var sectorChecksum) || sectorChecksum != checksum)
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene hierarchy object {i} does not match sector bone {boneIndex}");
            }

            if (parentIndex == -1)
            {
                if (parentChecksum != 0)
                {
                    throw new InvalidDataException(
                        $"THPS4 PC scene hierarchy root {i} has parent checksum 0x{parentChecksum:X8}");
                }
            }
            else if (parentIndex < 0 || parentIndex >= i || links[parentIndex].SectorChecksum != parentChecksum)
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene hierarchy object {i} has inconsistent parent " +
                    $"index/checksum ({parentIndex},0x{parentChecksum:X8})");
            }

            var transform = reader.ReadMatrix4X4($"hierarchy object {i} setup matrix");
            links[i] = new XbxLink
            {
                SectorChecksum = checksum,
                ParentChecksum = parentChecksum,
                ParentIndex = parentIndex,
                BoneIndex = boneIndex,
                Index = (ushort)boneIndex,
                Transform = transform
            };
        }

        if (links.Length != 0 && sectorsByBone.Count != links.Length)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene has {sectorsByBone.Count} hierarchy-bound sectors but {links.Length} objects");
        }

        return links;
    }
}

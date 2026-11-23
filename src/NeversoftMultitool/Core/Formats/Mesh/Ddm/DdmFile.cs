using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>
///     Parsed DDM (Xbox 3D mesh) file containing static level geometry.
/// </summary>
public sealed class DdmFile
{
    internal const int FileHeaderSize = 12;
    internal const int ObjectTableEntrySize = 8;
    internal const int ObjectHeaderSize = 136;
    internal const int MaterialSize = 152;
    internal const int VertexSize = 36;
    internal const int IndexSize = 2;
    internal const int SplitSize = 6;

    /// <summary>Original data-size word; it does not replace verification of the object-table extents.</summary>
    public uint DeclaredDataSize { get; init; }
    public required List<DdmObject> Objects { get; init; }

    /// <summary>
    ///     Parses a DDM file from disk.
    /// </summary>
    public static DdmFile Parse(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var reader = new BinaryReader(stream);
        return Parse(reader);
    }

    /// <summary>
    ///     Parses a DDM file from an in-memory byte buffer.
    /// </summary>
    public static DdmFile Parse(byte[] data)
        => Parse(data, CancellationToken.None);

    internal static DdmFile Parse(byte[] data, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(data, false);
        using var reader = new BinaryReader(stream);
        return Parse(reader, cancellationToken);
    }

    private static DdmFile Parse(BinaryReader reader, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = reader.BaseStream;

        EnsureRange(stream, 0, FileHeaderSize, "DDM file header");

        // File header: version (4) + dataSize (4) + objectCount (4)
        var version = reader.ReadUInt32();
        if (version != 1)
        {
            throw new InvalidDataException($"Unsupported DDM version: {version}");
        }

        var dataSize = reader.ReadUInt32();
        var objectCount = reader.ReadUInt32();

        if (objectCount > int.MaxValue)
        {
            throw new InvalidDataException($"DDM object count is too large: {objectCount}");
        }

        var objectTableSize = (long)objectCount * ObjectTableEntrySize;
        EnsureRange(stream, FileHeaderSize, objectTableSize, "DDM object table");
        var objectDataStart = FileHeaderSize + objectTableSize;

        // Object table: offset (4) + size (4) per entry
        var objectTable = new (uint Offset, uint Size)[(int)objectCount];
        for (var i = 0; i < objectCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            objectTable[i] = (reader.ReadUInt32(), reader.ReadUInt32());
        }

        var objects = new List<DdmObject>((int)objectCount);

        for (var i = 0; i < objectCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (offset, size) = objectTable[i];
            EnsureRange(stream, offset, size, $"DDM object {i}");

            if (offset < objectDataStart)
            {
                throw new InvalidDataException(
                    $"DDM object {i} starts at {offset}, before the object table ends at {objectDataStart}");
            }

            if (size < ObjectHeaderSize)
            {
                throw new InvalidDataException(
                    $"DDM object {i} declares {size} bytes, smaller than its {ObjectHeaderSize}-byte header");
            }

            stream.Seek((long)offset + 120, SeekOrigin.Begin);
            var materialCount = reader.ReadUInt32();
            var vertexCount = reader.ReadUInt32();
            var indexCount = reader.ReadUInt32();
            var splitCount = reader.ReadUInt32();

            var requiredSize = SplitTableOffset(materialCount, vertexCount, indexCount) + (long)splitCount * SplitSize;
            if (requiredSize > size)
            {
                throw new InvalidDataException(
                    $"DDM object {i} requires {requiredSize} bytes for its declared records, but its table span is {size} bytes");
            }

            stream.Seek(offset, SeekOrigin.Begin);
            objects.Add(ReadObject(reader, cancellationToken));
        }

        return new DdmFile { DeclaredDataSize = dataSize, Objects = objects };
    }

    /// <summary>Offset of the final, fixed-width split table relative to its object's start.</summary>
    internal static long SplitTableOffset(uint materials, uint vertices, uint indices) =>
        ObjectHeaderSize + (long)materials * MaterialSize + (long)vertices * VertexSize + (long)indices * IndexSize;

    private static void EnsureRange(Stream stream, long offset, long size, string description)
    {
        if (offset < 0 || size < 0 || offset > stream.Length || size > stream.Length - offset)
        {
            throw new InvalidDataException(
                $"{description} range ({offset}, {size}) exceeds the {stream.Length}-byte file");
        }
    }

    private static DdmObject ReadObject(BinaryReader reader, CancellationToken cancellationToken)
    {
        // Object header (136 bytes)
        var index = reader.ReadUInt32();
        var checksum = reader.ReadUInt32();
        var animSpeedX = reader.ReadSingle();
        var animSpeedY = reader.ReadSingle();
        var animRate = reader.ReadSingle();
        var animParams = reader.ReadUInt32();
        var flags = reader.ReadUInt32();

        var nameBytes = reader.ReadBytes(64);
        var name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');

        // Bounding box center (3 floats) + extents (3 floats) + sphere radius (1 float)
        var bboxCenterX = reader.ReadSingle();
        var bboxCenterY = reader.ReadSingle();
        var bboxCenterZ = reader.ReadSingle();
        var bboxExtentX = reader.ReadSingle();
        var bboxExtentY = reader.ReadSingle();
        var bboxExtentZ = reader.ReadSingle();
        var sphereRadius = reader.ReadSingle();

        var materialCount = reader.ReadUInt32();
        var vertexCount = reader.ReadUInt32();
        var indexCount = reader.ReadUInt32();
        var splitCount = reader.ReadUInt32();

        // Materials (152 bytes each)
        var materials = new List<DdmMaterial>((int)materialCount);
        for (var i = 0; i < materialCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            materials.Add(ReadMaterial(reader));
        }

        // Vertices (36 bytes each)
        var vertices = new List<DdmVertex>((int)vertexCount);
        for (var i = 0; i < vertexCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var x = reader.ReadSingle();
            var y = reader.ReadSingle();
            var z = reader.ReadSingle();
            var nx = reader.ReadSingle();
            var ny = reader.ReadSingle();
            var nz = reader.ReadSingle();
            // The original vertex declaration is D3DCOLOR (AARRGGBB), stored little-endian BGRA.
            var b = reader.ReadByte();
            var g = reader.ReadByte();
            var r = reader.ReadByte();
            var a = reader.ReadByte();
            var u = reader.ReadSingle();
            var v = reader.ReadSingle();

            vertices.Add(new DdmVertex(x, y, z, nx, ny, nz, r, g, b, a, u, v));
        }

        // Indices (2 bytes each)
        var indices = new ushort[indexCount];
        for (var i = 0; i < indexCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            indices[i] = reader.ReadUInt16();
        }

        // Material splits (6 bytes each)
        var splits = new List<DdmSplit>((int)splitCount);
        for (var i = 0; i < splitCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var matIdx = reader.ReadUInt16();
            var idxOffset = reader.ReadUInt16();
            var idxCount = reader.ReadUInt16();
            splits.Add(new DdmSplit(matIdx, idxOffset, idxCount));
        }

        return new DdmObject
        {
            Index = index,
            Name = name,
            Checksum = checksum,
            Flags = flags,
            AnimSpeedX = animSpeedX,
            AnimSpeedY = animSpeedY,
            AnimRate = animRate,
            AnimParams = animParams,
            BBoxCenterX = bboxCenterX,
            BBoxCenterY = bboxCenterY,
            BBoxCenterZ = bboxCenterZ,
            BBoxExtentX = bboxExtentX,
            BBoxExtentY = bboxExtentY,
            BBoxExtentZ = bboxExtentZ,
            SphereRadius = sphereRadius,
            Materials = materials,
            Vertices = vertices,
            Indices = indices,
            Splits = splits
        };
    }

    private static DdmMaterial ReadMaterial(BinaryReader reader)
    {
        var materialNameBytes = reader.ReadBytes(64);
        var materialName = Encoding.ASCII.GetString(materialNameBytes).TrimEnd('\0');

        var textureNameBytes = reader.ReadBytes(64);
        var textureName = Encoding.ASCII.GetString(textureNameBytes).TrimEnd('\0');

        var psxTextureIndex = reader.ReadUInt32();
        var diffuseR = reader.ReadByte();
        var diffuseG = reader.ReadByte();
        var diffuseB = reader.ReadByte();
        var diffuseA = reader.ReadByte();
        var emissive = reader.ReadSingle();
        var specularLevel = reader.ReadSingle();
        var glossiness = reader.ReadSingle();
        var flags = reader.ReadUInt32();

        return new DdmMaterial
        {
            Name = materialName,
            TextureName = textureName,
            PsxTextureIndex = psxTextureIndex,
            DiffuseR = diffuseR,
            DiffuseG = diffuseG,
            DiffuseB = diffuseB,
            DiffuseA = diffuseA,
            Emissive = emissive,
            SpecularLevel = specularLevel,
            Glossiness = glossiness,
            Flags = flags
        };
    }
}

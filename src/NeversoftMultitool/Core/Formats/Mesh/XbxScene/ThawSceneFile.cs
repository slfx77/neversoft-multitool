using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Parser for THAW PC/Xbox scene files (.skin.wpc, .mdl.wpc, .skin.xbx, .mdl.xbx).
///     Completely different format from THUG2 (XbxSceneFile): 32B file header, 0xBABEFACE sentinel,
///     parallel material pass arrays, CScene with relative offsets, 0x7FFF strip separators.
///     Format spec from nxtools fmt_thawscene_import.py.
/// </summary>
public static class ThawSceneFile
{
    private const uint BabefaceMagic = 0xBABEFACE;

    // The PC exporter fills the header's reserved words with this.
    private const uint ReservedFiller = 0xFAAABACA;
    internal const int MaxPasses = 4;
    private const int SMeshHeaderSize = 224;

    // Sector flags (shared with XbxSceneFile / nxtools constants.py)
    internal const int SecflagHasColors = 1 << 1;
    internal const int SecflagHasNormals = 1 << 2;
    internal const int SecflagHasWeights = 1 << 4;
    internal const int SecflagBillboard = 0x00800000;

    public static readonly string[] SupportedExtensions =
        [".skin.wpc", ".mdl.wpc", ".scn.wpc", ".skin.xbx", ".mdl.xbx", ".scn.xbx"];

    /// <summary>
    ///     Detect THAW scene format: not THUG2 (version 1,1,1), pre_material_header_size=16 at 0x21.
    ///     PAK-extracted PC worldzone MDLs may prepend a small CGeom header before the normal scene payload.
    /// </summary>
    /// <summary>
    ///     Whether the start of a file opens a PC scene whose material list, as its header states, ends past that start.
    ///     A zone's level model has about 1,400 materials, and its list can run past 400 KB.
    /// </summary>
    /// <param name="start">The start of the file.</param>
    /// <param name="fileLength">The length of the whole file.</param>
    internal static bool StatesMoreThan(ReadOnlySpan<byte> start, long fileLength)
    {
        if (start.Length < 0x30 || BinaryPrimitives.ReadUInt32BigEndian(start[4..]) != ReservedFiller || start[0x21] != 16)
        {
            return false;
        }

        var end = 0x20L + BinaryPrimitives.ReadInt32LittleEndian(start[0x24..]) + 16;
        return end > start.Length && end <= fileLength;
    }

    public static bool IsThawScene(byte[] data)
    {
        if (XbxSceneFile.IsXbxScene(data))
        {
            return false;
        }

        return TryFindSceneOffset(data, out _);
    }

    public static XbxScene Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    public static XbxScene Parse(byte[] data)
    {
        if (!TryFindSceneOffset(data, out var sceneOffset))
        {
            throw new InvalidDataException("Data does not contain a THAW scene payload");
        }

        if (sceneOffset > 0)
        {
            data = data[sceneOffset..];
        }

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);

        // ── File header (32 bytes) ──────────────────────────────────────────
        r.ReadUInt32(); // dq_offset (disqualifier block, unused here)
        r.BaseStream.Position = 32; // skip 28 reserved bytes

        // ── Material list ───────────────────────────────────────────────────
        var offMaterials = (int)r.BaseStream.Position; // = 32
        r.ReadByte(); // material_version (2 for WPC)
        r.ReadByte(); // pre_material_header_size (16)
        var materialCount = r.ReadUInt16();
        var matListSize = r.ReadInt32();
        r.ReadInt32(); // babeface_block_size
        r.ReadInt32(); // unknown

        var materials = new XbxMaterial[materialCount];
        for (var i = 0; i < materialCount; i++)
        {
            materials[i] = ThawSceneMeshSupport.ReadMaterial(r);
        }

        // Seek past all material data (incl. UV wibble/anim data at separate offsets)
        r.BaseStream.Position = offMaterials + matListSize;

        // Verify and skip 0xBABEFACE sentinel + padding
        if (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            var magic = r.ReadUInt32();
            if (magic == BabefaceMagic)
            {
                var padCount = r.ReadInt32();
                if (padCount > 0)
                {
                    r.BaseStream.Position += padCount;
                }
            }
        }

        // ── CScene object ───────────────────────────────────────────────────
        var offScene = (int)r.BaseStream.Position;
        r.ReadUInt16(); // scene_version
        r.ReadUInt16(); // CScene object size
        r.BaseStream.Position += 32; // reserved
        r.BaseStream.Position += 16; // bounds_min (vec4f)
        r.BaseStream.Position += 16; // bounds_max (vec4f)
        r.BaseStream.Position += 12; // sphere_pos (vec3f)
        r.ReadSingle(); // sphere_radius

        var numLinks = r.ReadInt32();
        if (numLinks < 0)
        {
            throw new InvalidDataException($"THAW scene link count {numLinks} is invalid");
        }

        r.BaseStream.Position += 32; // reserved
        var offHierarchy = offScene + r.ReadInt32();
        r.BaseStream.Position += 4; // reserved

        var sectorCount = r.ReadInt32();
        var offCSector = offScene + r.ReadInt32();
        var offCGeom = offScene + r.ReadInt32();
        r.ReadInt32(); // billboards offset
        r.ReadInt32(); // big_padding offset
        var offSMesh = offScene + r.ReadInt32();
        r.BaseStream.Position += 16; // reserved
        r.ReadInt32(); // unk_d

        if (sectorCount < 0)
        {
            throw new InvalidDataException($"THAW scene sector count {sectorCount} is invalid");
        }

        // ── CSectors (48 bytes each) ────────────────────────────────────────
        r.BaseStream.Position = offCSector;
        var sectorChecksums = new uint[sectorCount];
        var sectorFlags = new int[sectorCount];
        for (var i = 0; i < sectorCount; i++)
        {
            r.ReadInt32(); // always 0
            sectorChecksums[i] = r.ReadUInt32();
            sectorFlags[i] = r.ReadInt32();
            r.BaseStream.Position += 36; // null padding
        }

        // ── CGeoms (one per sector) ─────────────────────────────────────────
        r.BaseStream.Position = offCGeom;
        var meshStartIndices = new int[sectorCount];
        var meshCounts = new int[sectorCount];
        var runningMeshIndex = 0;

        for (var i = 0; i < sectorCount; i++)
        {
            r.ReadInt32(); // block_size
            r.BaseStream.Position += 20; // reserved
            r.BaseStream.Position += 16; // bounds_min (vec4f)
            r.BaseStream.Position += 16; // bounds_max (vec4f)
            r.BaseStream.Position += 12; // reserved
            meshCounts[i] = r.ReadInt32();
            r.BaseStream.Position += 32; // reserved

            meshStartIndices[i] = runningMeshIndex;
            runningMeshIndex += meshCounts[i];
        }

        // ── Hierarchy links (80 bytes per link, same format as THUG2) ───────
        XbxLink[] links = [];
        if (numLinks > 0)
        {
            r.BaseStream.Position = offHierarchy;
            links = XbxLinkTable.Read(r, numLinks);
        }

        // ── sMeshes + vertex/face data ──────────────────────────────────────
        var sectors = new XbxSector[sectorCount];
        for (var s = 0; s < sectorCount; s++)
        {
            var meshes = new XbxMesh[meshCounts[s]];
            for (var m = 0; m < meshCounts[s]; m++)
            {
                var headerOffset = offSMesh + SMeshHeaderSize * (meshStartIndices[s] + m);
                meshes[m] = ThawSceneMeshSupport.ReadSMesh(r, headerOffset, offScene, sectorFlags[s], materials);
            }

            sectors[s] = new XbxSector
            {
                Checksum = sectorChecksums[s],
                BoneIndex = Array.Find(links, link => link.SectorChecksum == sectorChecksums[s])?.BoneIndex ?? -1,
                Flags = sectorFlags[s],
                Meshes = meshes
            };
        }

        return new XbxScene
        {
            Materials = materials,
            Sectors = sectors,
            Links = links,
            ApplyHierarchyTransforms = XbxLinkTable.PlacesAll(links, sectors)
        };
    }

    internal static bool TryFindSceneOffset(ReadOnlySpan<byte> data, out int offset)
    {
        offset = 0;
        if (data.Length < 0x30)
        {
            return false;
        }

        if (LooksLikeSceneAt(data, 0))
        {
            return true;
        }

        for (var i = 4; i <= data.Length - 0x30; i += 4)
        {
            if (!LooksLikeSceneAt(data, i))
            {
                continue;
            }

            offset = i;
            return true;
        }

        return false;
    }

    private static bool LooksLikeSceneAt(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset + 0x30 > data.Length)
        {
            return false;
        }

        if (data[offset + 0x21] != 16)
        {
            return false;
        }

        var materialCount = BitConverter.ToUInt16(data[(offset + 0x22)..]);
        if (materialCount == 0 || materialCount >= 10000)
        {
            return false;
        }

        var materialListSize = BitConverter.ToInt32(data[(offset + 0x24)..]);
        if (materialListSize <= 0)
        {
            return false;
        }

        var afterMaterialList = offset + 0x20L + materialListSize;
        if (afterMaterialList + 16 > data.Length)
        {
            return false;
        }

        if (BitConverter.ToUInt32(data[(int)afterMaterialList..]) != BabefaceMagic)
        {
            return false;
        }

        var padCount = BitConverter.ToInt32(data[(int)(afterMaterialList + 4)..]);
        if (padCount < 0 || padCount > 0x100000)
        {
            return false;
        }

        var sceneOffset = afterMaterialList + 8 + padCount;
        if (sceneOffset + 4 > data.Length)
        {
            return false;
        }

        var sceneObjectSize = BitConverter.ToUInt16(data[(int)(sceneOffset + 2)..]);
        return sceneObjectSize is > 0 and < 0x1000;
    }
}

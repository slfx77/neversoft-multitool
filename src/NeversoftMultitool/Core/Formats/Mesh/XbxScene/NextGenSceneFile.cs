using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Xbox 360 / PS3 Neversoft scene files (<c>.skin.xen</c>, <c>.mdl.xen</c>,
///     <c>.scn.xen</c> and their <c>.ps3</c> twins), derived 2026-08-28.
///     <para>
///         The container is the shipped THAW <see cref="ThawSceneFile" /> layout read
///         BIG-ENDIAN, with the 28 reserved header bytes filled by a repeating
///         <c>FAAABACA</c> sentinel instead of zero; 0xBABEFACE plus its pad still
///         locate the CScene exactly where the little-endian reader expects. Every
///         struct inside it, however, has its own next-gen size — CScene 160,
///         CSector 64, CGeom 112, sMesh 128 — so "same family" buys the walk, not
///         the offsets.
///     </para>
///     <para>
///         Vertex and index data hang off a per-mesh pointer that lands on a 20-byte
///         GPU descriptor, with the buffer beginning at descriptor+20. The blob in
///         front of the vertex buffer is the exact byte-REVERSE of the one in front
///         of the index buffer, which marks it as runtime state rather than authored
///         layout — so the stride is taken from <c>vertexByteSize / vertexCount</c>,
///         which is exact on every mesh measured, and never read out of the
///         descriptor.
///     </para>
///     <para>
///         Proven against the GameCube twin of the same asset, whose GX display-list
///         reader shares no code with this one: <c>baseball_bat</c> decodes to 107
///         vertices, 152 triangles, an identical bounding box, and 107/107
///         byte-identical positions. Corpus: 3,960/3,960 THAW Xbox 360 scene files
///         and 95,571 meshes parse, and across the non-skinned .mdl/.scn families
///         no index falls outside its mesh and no position falls outside the file's
///         own declared bounding box.
///     </para>
///     <para>
///         The exact THAW Xen skin route also consumes its v3 material table as
///         fixed 0x1DC-byte records. Only source-slot-zero texture/addressing and
///         sidedness enter rendering; every active role-zero/auxiliary slot and
///         every unproved packed field remains explicit native metadata.
///     </para>
///     <para>
///         Project 8 and Proving Ground share the container but are a later revision,
///         read by <see cref="NextGenLaterRevision" />. Their CScene field offsets are
///         NOT stable across file kinds, so the mesh table is LOCATED by anchoring on
///         the buffers' own 16-byte <c>CAFEBAB4</c> magic instead of being trusted from
///         CScene, and their geometry is split differently: positions live in a chain
///         of batches and the index buffer sits at the END of a second block behind a
///         big-endian <c>FACEF001 FACEF000</c> header.
///     </para>
/// </summary>
public static class NextGenSceneFile
{
    private const uint Sentinel = 0xFAAABACA;
    private const uint BabefaceMagic = 0xBABEFACE;

    /// <summary>Size of the GPU descriptor that precedes each buffer.</summary>
    private const int BufferDescriptorSize = 20;

    private const int SMeshRecordSize = 128;
    private const int SectorRecordSize = 64;
    private const int GeomRecordSize = 112;
    private const int ThawV3MaterialHeaderSize = 0x10;
    private const int ThawV3MaterialRecordSize = 0x1DC;
    private const int ThawV3MaterialSlotCount = 6;
    private const int StripRestart = 0x7FFF;
    private const uint ThawSkinBufferMagic = 0xCAFEBAB4;

    public static readonly string[] SupportedExtensions =
        [".skin.xen", ".mdl.xen", ".scn.xen", ".skin.ps3", ".mdl.ps3", ".scn.ps3"];

    private static readonly (string Scene, string Vram)[] Ps3VramKinds =
    [
        (".skin.ps3", ".skiv.ps3"), (".mdl.ps3", ".mdv.ps3"), (".scn.ps3", ".scv.ps3")
    ];

    /// <summary>
    ///     The repeating sentinel in the reserved header words, plus a big-endian
    ///     read of the header it introduces.
    ///     <para>
    ///         <b>The sentinel alone is NOT a next-gen marker.</b> It looked like one
    ///         — seven consecutive copies of a memorable constant — but it is just
    ///         what Neversoft's exporter writes into those reserved bytes, and all
    ///         723 THAW <b>PC</b> scene files carry it too. Detecting on the sentinel
    ///         alone claimed every one of them, because this check sits ahead of the
    ///         little-endian THAW reader in the routing ladder. What actually
    ///         separates the platforms is byte order, so the test is that the header
    ///         resolves when read BIG-endian: a little-endian file's material-list
    ///         size comes back byte-swapped and absurd, and its 0xBABEFACE sentinel
    ///         is not where the big-endian walk expects it.
    ///     </para>
    /// </summary>
    public static bool IsNextGenScene(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x40)
        {
            return false;
        }

        for (var o = 4; o < 32; o += 4)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(data[o..]) != Sentinel)
            {
                return false;
            }
        }

        return TryFindSceneOffset(data, out _);
    }

    /// <summary>
    ///     Walks past the material list to the CScene, big-endian. Returns false
    ///     rather than throwing so it can double as the detection predicate.
    /// </summary>
    private static bool TryFindSceneOffset(ReadOnlySpan<byte> data, out int scene)
    {
        scene = 0;
        if (data.Length < 0x28)
        {
            return false;
        }

        var materialListSize = BinaryPrimitives.ReadInt32BigEndian(data[0x24..]);
        if (materialListSize <= 0 || materialListSize > data.Length)
        {
            return false;
        }

        var afterMaterials = 0x20 + materialListSize;
        if (afterMaterials < 0 || afterMaterials + 8 > data.Length)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(data[afterMaterials..]) != BabefaceMagic)
        {
            return false;
        }

        var pad = BinaryPrimitives.ReadInt32BigEndian(data[(afterMaterials + 4)..]);
        if (pad < 0 || pad > data.Length)
        {
            return false;
        }

        var candidate = afterMaterials + 8 + pad;
        if (candidate < 0 || candidate >= data.Length)
        {
            return false;
        }

        scene = candidate;
        return true;
    }

    /// <summary>
    ///     The sibling file a PlayStation 3 scene keeps its attribute and index
    ///     blocks in, or null when this is not a PS3 scene. The kind is swapped
    ///     rather than suffixed: <c>.skin.ps3</c> pairs with <c>.skiv.ps3</c>,
    ///     <c>.mdl.ps3</c> with <c>.mdv.ps3</c>, <c>.scn.ps3</c> with
    ///     <c>.scv.ps3</c>.
    /// </summary>
    public static string? GetVramCompanionName(string fileName)
    {
        foreach (var (scene, vram) in Ps3VramKinds)
        {
            if (fileName.EndsWith(scene, StringComparison.OrdinalIgnoreCase))
            {
                return string.Concat(fileName.AsSpan(0, fileName.Length - scene.Length), vram);
            }
        }

        return null;
    }

    /// <summary>
    ///     True only for THAW's Xbox 360 skin filename. Content is still checked
    ///     independently before this name is allowed to authorize a Xen skeleton.
    /// </summary>
    public static bool IsThawXenSkinFileName(string fileName)
    {
        return fileName.EndsWith(".skin.xen", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     True only for a PlayStation 3 native-skin filename. Content and the
    ///     required VRAM companion are checked independently before this name may
    ///     authorize a PS3 skeleton.
    /// </summary>
    public static bool IsLaterPs3SkinFileName(string fileName)
    {
        return fileName.EndsWith(".skin.ps3", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     The exact THAW CScene table layout, independently of a skin suffix or
    ///     the deeper per-mesh skin proof. This lets callers route a claimed THAW
    ///     skin into the strict parser without misclassifying later Xen revisions.
    /// </summary>
    public static bool UsesThawSceneLayout(byte[] data)
    {
        return IsNextGenScene(data)
               && TryFindSceneOffset(data, out var scene)
               && SceneLayout.TryResolve(data, scene, out _);
    }

    /// <summary>
    ///     Exact, fail-closed THAW Xbox 360 skin classifier. The suffix establishes
    ///     authored intent; the strict parse proves the THAW table layout, sector
    ///     skin flag, declaration, position/weight batches, attribute stream and
    ///     topology. Later Project 8 / Proving Ground skins therefore do not pass.
    /// </summary>
    public static bool IsThawXenSkin(string fileName, byte[] data)
    {
        if (!IsThawXenSkinFileName(fileName))
        {
            return false;
        }

        try
        {
            _ = ParseThawXenSkin(fileName, data);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Exact Project 8 / Proving Ground Xbox 360 native-skin classifier. A
    ///     suffix alone is never sufficient: this requires the later (not THAW)
    ///     table layout, a descriptor for every mesh, and complete class-ordered
    ///     position/weight batch chains. PS3 and descriptor-less level geometry are
    ///     outside this contract.
    /// </summary>
    public static bool IsLaterXenSkin(string fileName, byte[] data)
    {
        if (!IsThawXenSkinFileName(fileName))
        {
            return false;
        }

        try
        {
            _ = ParseLaterXenSkin(fileName, data);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                       or OverflowException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Exact Project 8 PlayStation 3 native-skin classifier. The scene owns
    ///     its position/weight batches while <paramref name="vram" /> owns the raw
    ///     attribute and index ranges. Proving Ground's incompatible long
    ///     descriptor never passes this contract.
    /// </summary>
    public static bool IsLaterPs3Skin(string fileName, byte[] data, byte[] vram)
    {
        if (!IsLaterPs3SkinFileName(fileName))
        {
            return false;
        }

        try
        {
            _ = ParseLaterPs3Skin(fileName, data, vram);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                       or OverflowException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Reads the one proven native Xen skin layout. Unlike the general scene
    ///     reader, every structural mismatch is fatal so malformed skin data can
    ///     never fall back to interpreting its colour/UV stream as positions.
    /// </summary>
    public static XbxScene ParseThawXenSkin(string fileName, byte[] data)
    {
        try
        {
            if (!IsThawXenSkinFileName(fileName))
            {
                throw new InvalidDataException("THAW Xbox 360 skin parsing requires a .skin.xen filename");
            }

            if (!IsNextGenScene(data))
            {
                throw new InvalidDataException("Not a next-gen Neversoft scene (missing FAAABACA sentinel)");
            }

            var scene = FindSceneOffset(data);
            if (!SceneLayout.TryResolve(data, scene, out var layout))
            {
                throw new InvalidDataException("The file does not use the exact THAW Xbox 360 scene layout");
            }

            var materials = ReadExactThawXenV3Materials(data);
            return ParseThawLayout(
                data,
                scene,
                layout,
                true,
                materials);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("THAW Xbox 360 skin contains overflowing counts or pointers", ex);
        }
    }

    /// <summary>
    ///     Reads the exact native weighted Project 8 / Proving Ground Xbox 360 skin
    ///     profile. The ordinary <c>Parse</c> entry point
    ///     remains the rigid recovery reader and does not publish skin provenance.
    /// </summary>
    public static XbxScene ParseLaterXenSkin(string fileName, byte[] data)
    {
        try
        {
            if (!IsThawXenSkinFileName(fileName))
            {
                throw new InvalidDataException("Later Xbox 360 skin parsing requires a .skin.xen filename");
            }

            if (!IsNextGenScene(data))
            {
                throw new InvalidDataException("Not a next-gen Neversoft scene (missing FAAABACA sentinel)");
            }

            var scene = FindSceneOffset(data);
            if (SceneLayout.TryResolve(data, scene, out _))
            {
                throw new InvalidDataException("The file uses THAW's Xbox 360 scene layout, not the later skin layout");
            }

            return NextGenLaterRevision.ParseExactXenSkin(data, scene);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Later Xbox 360 skin contains overflowing counts or pointers", ex);
        }
    }

    /// <summary>
    ///     Reads the exact native weighted Project 8 PlayStation 3 skin profile.
    ///     The ordinary <c>Parse</c> entry point remains the rigid recovery reader
    ///     and does not publish skin provenance.
    /// </summary>
    public static XbxScene ParseLaterPs3Skin(string fileName, byte[] data, byte[] vram)
    {
        try
        {
            if (!IsLaterPs3SkinFileName(fileName))
            {
                throw new InvalidDataException("Later PS3 skin parsing requires a .skin.ps3 filename");
            }

            if (!IsNextGenScene(data))
            {
                throw new InvalidDataException("Not a next-gen Neversoft scene (missing FAAABACA sentinel)");
            }

            ArgumentNullException.ThrowIfNull(vram);

            var scene = FindSceneOffset(data);
            if (SceneLayout.TryResolve(data, scene, out _))
            {
                throw new InvalidDataException(
                    "The file uses THAW's Xbox 360 scene layout, not the later PS3 skin layout");
            }

            return NextGenLaterRevision.ParseExactPs3Skin(data, scene, vram);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Later PS3 skin contains overflowing counts or pointers", ex);
        }
    }

    public static XbxScene Parse(byte[] data, byte[]? vram = null)
    {
        if (!IsNextGenScene(data))
        {
            throw new InvalidDataException("Not a next-gen Neversoft scene (missing FAAABACA sentinel)");
        }

        var scene = FindSceneOffset(data);

        // Project 8 and Proving Ground share this container but moved the CScene
        // tables, so they are read by their own path rather than at THAW's offsets.
        if (!SceneLayout.TryResolve(data, scene, out var layout))
        {
            return NextGenLaterRevision.Parse(data, scene, vram);
        }

        return ParseThawLayout(
            data,
            scene,
            layout,
            HasSkinnedSector(data, layout),
            null);
    }

    private static bool HasSkinnedSector(byte[] data, SceneLayout layout)
    {
        for (var i = 0; i < layout.SectorCount; i++)
        {
            var offset = (long)layout.SectorTable + SectorRecordSize * i;
            RequireRange(data.Length, offset, SectorRecordSize, "next-gen CSector");
            if ((ReadInt32(data, checked((int)offset) + 0x1C) & 0x10) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static XbxScene ParseThawLayout(
        byte[] data,
        int scene,
        SceneLayout layout,
        bool requireThawSkin,
        XbxMaterial[]? exactMaterials)
    {
        var sectors = new XbxSector[layout.SectorCount];
        var materials = new Dictionary<uint, XbxMaterial>();
        if (exactMaterials != null)
        {
            foreach (var material in exactMaterials)
            {
                materials.Add(material.Checksum, material);
            }
        }

        long meshIndex = 0;
        long parsedMeshCount = 0;

        for (var s = 0; s < layout.SectorCount; s++)
        {
            var sectorOffset = layout.SectorTable + SectorRecordSize * s;
            var geomOffset = layout.GeomTable + GeomRecordSize * s;
            RequireRange(data.Length, sectorOffset, SectorRecordSize, "next-gen CSector");
            RequireRange(data.Length, geomOffset, GeomRecordSize, "next-gen CGeom");

            var meshCount = ReadInt32(data, geomOffset + 0x5C);
            if (meshCount < 0 || meshCount > 0xFFFF)
            {
                throw new InvalidDataException($"Next-gen CGeom mesh count {meshCount} is invalid");
            }

            var sectorFlags = ReadInt32(data, sectorOffset + 0x1C);
            if (requireThawSkin && (sectorFlags & 0x10) == 0)
            {
                throw new InvalidDataException("THAW Xbox 360 skin sector is missing flag 0x10");
            }

            var meshes = new XbxMesh[meshCount];
            for (var m = 0; m < meshCount; m++)
            {
                var meshRecord = layout.MeshTable
                                 + SMeshRecordSize * (meshIndex + m);
                RequireRange(data.Length, meshRecord, SMeshRecordSize, "next-gen sMesh");
                meshes[m] = ReadMesh(
                    data,
                    scene,
                    checked((int)meshRecord),
                    materials,
                    requireThawSkin,
                    exactMaterials != null);
                parsedMeshCount++;
            }

            meshIndex += meshCount;

            sectors[s] = new XbxSector
            {
                Checksum = ReadUInt32(data, sectorOffset + 4),
                BoneIndex = -1,
                Flags = sectorFlags,
                BboxMin = ReadVec3(data, geomOffset + 0x20),
                BboxMax = ReadVec3(data, geomOffset + 0x30),
                Meshes = meshes
            };
        }

        if (requireThawSkin && parsedMeshCount == 0)
        {
            throw new InvalidDataException("THAW Xbox 360 skin contains no meshes");
        }

        return new XbxScene
        {
            // The exact route retains authored table order (including a material
            // not referenced by a mesh). Generic recovery preserves its existing
            // mesh-encounter placeholder order.
            Materials = exactMaterials ?? materials.Values.ToArray(),
            Sectors = sectors,
            Links = [],
            NativeSkinProfile = requireThawSkin
                ? XbxNativeSkinProfile.ThawXen
                : XbxNativeSkinProfile.None
        };
    }

    /// <summary>
    ///     Reads the fixed THAW Xbox 360 v3 material table. This is intentionally
    ///     called only by <see cref="ParseThawXenSkin" />: later games share the
    ///     outer container, while generic/renamed THAW scenes have not been admitted
    ///     to the exact skin-and-texture ownership corpus.
    /// </summary>
    private static XbxMaterial[] ReadExactThawXenV3Materials(byte[] data)
    {
        const int listOffset = 0x20;
        RequireRange(data.Length, listOffset, ThawV3MaterialHeaderSize,
            "THAW Xbox 360 v3 material header");

        var version = data[listOffset];
        var headerSize = data[listOffset + 1];
        if (version != 3 || headerSize != ThawV3MaterialHeaderSize)
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 skin material header is v{version}/0x{headerSize:X2}, " +
                "expected v3/0x10");
        }

        var materialCount = ReadUInt16(data, listOffset + 2);
        if (materialCount == 0)
        {
            throw new InvalidDataException("THAW Xbox 360 skin contains no v3 materials");
        }

        var listSize = ReadUInt32(data, listOffset + 4);
        var expectedListSize = checked(
            ThawV3MaterialHeaderSize + (long)materialCount * ThawV3MaterialRecordSize);
        if (listSize != expectedListSize)
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 v3 material list size {listSize} does not equal " +
                $"0x10 + {materialCount} * 0x1DC");
        }

        RequireRange(data.Length, listOffset, expectedListSize,
            "THAW Xbox 360 v3 material list");

        var materials = new XbxMaterial[materialCount];
        var checksums = new HashSet<uint>();
        for (var index = 0; index < materialCount; index++)
        {
            var record = checked(
                listOffset + ThawV3MaterialHeaderSize + index * ThawV3MaterialRecordSize);
            RequireRange(data.Length, record, ThawV3MaterialRecordSize,
                "THAW Xbox 360 v3 material record");

            var checksum = ReadUInt32(data, record);
            if (!checksums.Add(checksum))
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 v3 material checksum 0x{checksum:X8} is duplicated");
            }

            var authoredPassCount = checked((int)ReadUInt32(data, record + 0x08));
            if (authoredPassCount is 0 or > ThawV3MaterialSlotCount)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 v3 material 0x{checksum:X8} has invalid pass count " +
                    authoredPassCount);
            }

            var sourcePasses = new ThawXenV3PassInfo[authoredPassCount];
            for (var passIndex = 0; passIndex < sourcePasses.Length; passIndex++)
            {
                var rawFlags = ReadUInt32(data, record + 0x40 + passIndex * 4);
                var role = (rawFlags & 0x00030000u) >> 16;
                if (role == 3)
                {
                    throw new InvalidDataException(
                        $"THAW Xbox 360 v3 material 0x{checksum:X8} pass {passIndex} " +
                        "uses unsupported GPU role 3");
                }

                var passRawAddressing = ReadUInt32(data, record + 0xE8 + passIndex * 4);
                var addressU = passRawAddressing & 0xFFFF;
                var addressV = passRawAddressing >> 16;
                if (addressU > 1 || addressV > 1)
                {
                    throw new InvalidDataException(
                        $"THAW Xbox 360 v3 material 0x{checksum:X8} pass {passIndex} " +
                        $"has unsupported addressing word 0x{passRawAddressing:X8}");
                }

                var colorOffset = record + 0x70 + passIndex * 16;
                sourcePasses[passIndex] = new ThawXenV3PassInfo(
                    passIndex,
                    rawFlags,
                    ReadUInt32(data, record + 0x58 + passIndex * 4),
                    ReadUInt32(data, colorOffset),
                    ReadUInt32(data, colorOffset + 4),
                    ReadUInt32(data, colorOffset + 8),
                    ReadUInt32(data, colorOffset + 12),
                    ReadUInt32(data, record + 0xD0 + passIndex * 4),
                    passRawAddressing);
            }

            if (!sourcePasses[0].IsColorPass)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 v3 material 0x{checksum:X8} has no role-zero base pass");
            }

            // All role-zero values are a proven cross-platform projection, but
            // only source slot zero has safe portable render semantics today.
            // Later color passes stay beside the auxiliary roles in native
            // metadata until their packed blend words are derived.
            foreach (var sourcePass in sourcePasses.Where(static pass => pass.IsColorPass))
            {
                if (!IsFinite(sourcePass.Color))
                {
                    throw new InvalidDataException(
                        $"THAW Xbox 360 v3 material 0x{checksum:X8} pass " +
                        $"{sourcePass.SourceIndex} has a non-finite color");
                }
            }

            var basePass = sourcePasses[0];
            var baseColor = basePass.Color;
            var rawAddressing = basePass.RawAddressingWord;
            var sourceInfo = new ThawXenV3MaterialInfo(
                version,
                headerSize,
                ReadUInt32(data, record + 0x04),
                ReadUInt32(data, record + 0x0C),
                ReadUInt32(data, record + 0x10),
                ReadUInt32(data, record + 0x2C),
                sourcePasses);
            if (sourceInfo.DoubleSidedByte > 1)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 v3 material 0x{checksum:X8} has invalid " +
                    $"double-sided byte {sourceInfo.DoubleSidedByte}");
            }

            materials[index] = new XbxMaterial
            {
                Checksum = checksum,
                // +0x04 is only a name-like raw word. Do not publish it through
                // the legacy resolved-name field until its meaning is proved.
                NameChecksum = checksum,
                NumPasses = 1,
                // +0x10 proves that a cutoff is enabled, not its D3D threshold.
                AlphaCutoff = 0,
                Sorted = false,
                DrawOrder = 0,
                SingleSided = sourceInfo.DoubleSidedByte == 0,
                NoBfc = false,
                ZBias = 0,
                Grassify = false,
                Passes =
                [
                    new XbxPass
                    {
                        TextureChecksum = basePass.TextureChecksum,
                        // Raw flags/blend are metadata-only: the established
                        // compositor interprets the legacy PC/Xbox bit layout.
                        Flags = 0,
                        HasColor = true,
                        Color = new Vector3(baseColor.X, baseColor.Y, baseColor.Z),
                        ColorW = baseColor.W,
                        BlendMode = 0,
                        FixedAlpha = 0,
                        UAddressing = ThawSceneMeshSupport.ConvertThawAddressMode(
                            rawAddressing & 0xFFFF),
                        VAddressing = ThawSceneMeshSupport.ConvertThawAddressMode(
                            rawAddressing >> 16)
                    }
                ],
                ThawXenV3 = sourceInfo
            };
        }

        return materials;
    }

    /// <summary>Container walk: material list, then the 0xBABEFACE sentinel and its pad.</summary>
    private static int FindSceneOffset(byte[] data)
    {
        var materialListSize = ReadInt32(data, 0x24);
        if (materialListSize <= 0 || materialListSize > data.Length)
        {
            throw new InvalidDataException($"Next-gen material list size {materialListSize} is invalid");
        }

        var afterMaterials = 0x20 + materialListSize;
        RequireRange(data.Length, afterMaterials, 8, "next-gen BABEFACE sentinel");
        if (ReadUInt32(data, afterMaterials) != BabefaceMagic)
        {
            throw new InvalidDataException("Next-gen scene is missing its 0xBABEFACE sentinel");
        }

        var pad = ReadInt32(data, afterMaterials + 4);
        if (pad < 0 || pad > data.Length)
        {
            throw new InvalidDataException($"Next-gen scene pad {pad} is invalid");
        }

        var scene = afterMaterials + 8 + pad;
        if (scene < 0 || scene >= data.Length)
        {
            throw new InvalidDataException("Next-gen CScene lies past the end of the file");
        }

        return scene;
    }

    private static XbxMesh ReadMesh(
        byte[] data,
        int scene,
        int record,
        Dictionary<uint, XbxMaterial> materials,
        bool requireThawSkin,
        bool requireKnownMaterial)
    {
        RequireRange(data.Length, record, SMeshRecordSize, "next-gen sMesh");

        var materialChecksum = ReadUInt32(data, record + 0x14);
        if (!materials.ContainsKey(materialChecksum))
        {
            if (requireKnownMaterial)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 skin mesh references missing v3 material 0x{materialChecksum:X8}");
            }

            materials[materialChecksum] = BuildMaterial(materialChecksum);
        }

        var declaration = VertexDeclaration.Read(data, record + 0x18);
        var indexCount = ReadUInt16(data, record + 0x20);
        var vertexCount = ReadUInt16(data, record + 0x22);
        var vertexBuffer = ReadUInt32(data, record + 0x50);
        var vertexBytes = ReadUInt32(data, record + 0x5C);
        var indexBuffer = ReadUInt32(data, record + 0x70);

        var sourceBatchCount = 0;
        var vertices = requireThawSkin
            ? ReadThawSkinVertices(
                data,
                scene,
                record,
                vertexBuffer,
                vertexBytes,
                vertexCount,
                declaration,
                out sourceBatchCount)
            : ReadVertices(data, scene, vertexBuffer, vertexBytes, vertexCount, declaration);
        var indices = ReadIndices(
            data,
            scene,
            indexBuffer,
            indexCount,
            requireThawSkin,
            vertexCount);

        return new XbxMesh
        {
            // THAW Xen stores a leading unresolved word before the sphere center.
            BsphereCenter = ReadVec3(data, record + 4),
            BsphereRadius = ReadSingle(data, record + 0x10),
            MaterialChecksum = materialChecksum,
            Vertices = vertices,
            FaceIndices = indices,
            SourceVertexBatchCount = sourceBatchCount,
            IsPreTriangulated = true
        };
    }

    private static XbxVertex[] ReadThawSkinVertices(
        byte[] data,
        int scene,
        int record,
        uint attributePointer,
        uint attributeByteSize,
        int vertexCount,
        VertexDeclaration declaration,
        out int batchCount)
    {
        batchCount = 0;
        if (declaration != VertexDeclaration.ThawSkin)
        {
            throw new InvalidDataException(
                "THAW Xbox 360 skin mesh does not use declaration 14 18 20 1C");
        }

        if (vertexCount <= 0)
        {
            throw new InvalidDataException("THAW Xbox 360 skin mesh has no vertices");
        }

        if (attributePointer is 0 or uint.MaxValue || attributeByteSize == 0)
        {
            throw new InvalidDataException("THAW Xbox 360 skin attribute stream is missing");
        }

        var attributeStride = data[record + 0x6E];
        if (attributeStride is not (12 or 20 or 28 or 36 or 44))
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 skin attribute stride {attributeStride} is invalid");
        }

        var expectedAttributeBytes = checked((long)attributeStride * vertexCount);
        if (attributeByteSize != expectedAttributeBytes)
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 skin attribute size {attributeByteSize} does not equal " +
                $"{vertexCount} * {attributeStride}");
        }

        var attributeStart = ResolvePointer(
            data.Length,
            scene,
            attributePointer,
            BufferDescriptorSize,
            expectedAttributeBytes,
            "THAW Xbox 360 skin attribute stream");

        var positionPointer = ReadUInt32(data, record + 0x74);
        var descriptor = ResolvePointer(
            data.Length,
            scene,
            positionPointer,
            0,
            0x30,
            "THAW Xbox 360 skin position descriptor");
        for (var i = 0; i < 4; i++)
        {
            if (ReadUInt32(data, descriptor + i * 4) != ThawSkinBufferMagic)
            {
                throw new InvalidDataException(
                    "THAW Xbox 360 skin position descriptor is missing CAFEBAB4 x4");
            }
        }

        var declaredBatchCount = (long)ReadUInt32(data, descriptor + 0x14)
                                 + ReadUInt32(data, descriptor + 0x18)
                                 + ReadUInt32(data, descriptor + 0x1C);
        if (declaredBatchCount <= 0 || declaredBatchCount > vertexCount)
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 skin descriptor declares invalid batch count {declaredBatchCount}");
        }

        var vertices = new XbxVertex[vertexCount];
        var produced = 0;
        var cursor = descriptor + 0x20;
        while (produced < vertexCount)
        {
            if (batchCount >= declaredBatchCount)
            {
                throw new InvalidDataException(
                    "THAW Xbox 360 skin batches exceed the descriptor's declared count");
            }

            RequireRange(data.Length, cursor, 16, "THAW Xbox 360 skin batch header");
            var count = ReadUInt32(data, cursor);
            if (count == 0 || count > (uint)(vertexCount - produced))
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 skin batch count {count} exceeds its remaining vertex count");
            }

            var palette0 = data[cursor + 4];
            var palette1 = data[cursor + 5];
            var palette2 = data[cursor + 6];
            var palette3 = data[cursor + 7];
            if (palette3 != 0)
            {
                throw new InvalidDataException("THAW Xbox 360 skin palette slot 3 is not zero");
            }

            if (palette0 > 51 || palette1 > 51 || palette2 > 51)
            {
                throw new InvalidDataException("THAW Xbox 360 skin palette index exceeds 51");
            }

            if (ReadUInt32(data, cursor + 8) != ReadUInt32(data, cursor + 12))
            {
                throw new InvalidDataException(
                    "THAW Xbox 360 skin batch trailing words do not agree");
            }

            cursor += 16;
            var positionBytes = checked((long)count * 32);
            RequireRange(data.Length, cursor, positionBytes, "THAW Xbox 360 skin position batch");
            for (var i = 0; i < count; i++)
            {
                var globalIndex = produced + i;
                var positionOffset = cursor + i * 32;
                var position = ReadVec3(data, positionOffset);
                if (!IsFinite(position))
                {
                    throw new InvalidDataException("THAW Xbox 360 skin position is not finite");
                }

                var firstLane = ReadUInt16(data, positionOffset + 0x0C);
                var secondLane = ReadUInt16(data, positionOffset + 0x0E);
                var weightedSum = (uint)firstLane + secondLane;
                if (weightedSum > ushort.MaxValue)
                {
                    throw new InvalidDataException("THAW Xbox 360 skin weight lanes exceed 65535");
                }

                var attributeOffset = attributeStart + globalIndex * attributeStride;
                var b = data[attributeOffset];
                var g = data[attributeOffset + 1];
                var r = data[attributeOffset + 2];
                var a = data[attributeOffset + 3];
                var u = ReadSingle(data, attributeOffset + 4);
                var v = ReadSingle(data, attributeOffset + 8);
                if (!float.IsFinite(u) || !float.IsFinite(v))
                {
                    throw new InvalidDataException("THAW Xbox 360 skin texture coordinate is not finite");
                }

                // Only the first float2 is proven to be UV0. Later stride slots
                // are retained as opaque data by the format and can contain
                // FFFFFFFF sentinels rather than authored texture coordinates.

                var secondWeight = firstLane / 65535f;
                var firstWeight = secondLane / 65535f;
                var residualWeight = (ushort.MaxValue - weightedSum) / 65535f;
                vertices[globalIndex] = new XbxVertex
                {
                    Position = position,
                    Normal = UnpackNormal(ReadUInt32(data, positionOffset + 0x10)),
                    HasNormal = true,
                    Color = new Vector4(r / 128f, g / 128f, b / 128f, a / 128f),
                    HasColor = true,
                    TexCoord = new Vector2(u, 1f - v),
                    HasSkinData = true,
                    BoneIndex0 = palette0,
                    BoneIndex1 = palette1,
                    BoneIndex2 = palette2,
                    BoneIndex3 = 0,
                    BoneWeight0 = firstWeight,
                    BoneWeight1 = secondWeight,
                    BoneWeight2 = residualWeight,
                    BoneWeight3 = 0f
                };
            }

            cursor = checked(cursor + (int)positionBytes);
            produced += checked((int)count);
            batchCount++;
        }

        if (batchCount != declaredBatchCount)
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 skin read {batchCount} batches, expected {declaredBatchCount}");
        }

        return vertices;
    }

    /// <summary>
    ///     Generic next-gen recovery emits opaque single-pass placeholders keyed
    ///     by the mesh checksum. Exact THAW Xen skins bypass this helper and require
    ///     every mesh checksum to resolve in their strictly parsed v3 table.
    /// </summary>
    private static XbxMaterial BuildMaterial(uint checksum)
    {
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            SingleSided = false,
            Passes = [new XbxPass { TextureChecksum = 0, HasColor = false }]
        };
    }

    private static XbxVertex[] ReadVertices(
        byte[] data, int scene, uint pointer, uint byteSize, int count, VertexDeclaration declaration)
    {
        if (count <= 0 || pointer == 0 || pointer == uint.MaxValue || byteSize == 0)
        {
            return [];
        }

        // The descriptor in front of the buffer is runtime state (the vertex copy
        // is the index copy's bytes reversed), so the stride comes from the
        // authored size/count pair, which divides exactly on every mesh measured.
        if (byteSize % (uint)count != 0)
        {
            return [];
        }

        var stride = (int)(byteSize / (uint)count);
        if (stride < 12 || stride > 256)
        {
            return [];
        }

        var start = scene + (int)pointer + BufferDescriptorSize;
        if (start < 0 || byteSize > (uint)(data.Length - start))
        {
            return [];
        }

        var vertices = new XbxVertex[count];
        for (var i = 0; i < count; i++)
        {
            var o = start + stride * i;
            var vertex = new XbxVertex
            {
                Position = ReadVec3(data, o),
                Color = Vector4.One
            };

            if (declaration.Normal >= 0 && declaration.Normal + 4 <= stride)
            {
                vertex.Normal = UnpackNormal(ReadUInt32(data, o + declaration.Normal));
                vertex.HasNormal = true;
            }

            if (declaration.Color >= 0 && declaration.Color + 4 <= stride)
            {
                // BGRA with 128 = 1.0, the Neversoft convention shared with the
                // little-endian THAW reader.
                var b = data[o + declaration.Color];
                var g = data[o + declaration.Color + 1];
                var r = data[o + declaration.Color + 2];
                var a = data[o + declaration.Color + 3];
                vertex.Color = new Vector4(r / 128f, g / 128f, b / 128f, a / 128f);
                vertex.HasColor = true;
            }

            if (declaration.TexCoord >= 0 && declaration.TexCoord + 8 <= stride)
            {
                vertex.TexCoord = new Vector2(
                    ReadSingle(data, o + declaration.TexCoord),
                    1.0f - ReadSingle(data, o + declaration.TexCoord + 4));
            }

            vertices[i] = vertex;
        }

        return vertices;
    }

    private static ushort[] ReadIndices(
        byte[] data,
        int scene,
        uint pointer,
        int count,
        bool strict = false,
        int vertexCount = 0)
    {
        if (count <= 0 || pointer == 0 || pointer == uint.MaxValue)
        {
            if (strict)
            {
                throw new InvalidDataException("THAW Xbox 360 skin index stream is missing");
            }

            return [];
        }

        var byteCount = (long)count * 2;
        int start;
        try
        {
            start = ResolvePointer(
                data.Length,
                scene,
                pointer,
                BufferDescriptorSize,
                byteCount,
                "next-gen index stream");
        }
        catch (InvalidDataException) when (!strict)
        {
            return [];
        }

        var raw = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            raw[i] = ReadUInt16(data, start + 2 * i);
            if (strict && raw[i] != StripRestart && raw[i] >= vertexCount)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 skin index {raw[i]} exceeds vertex count {vertexCount}");
            }
        }

        var triangles = Triangulate(raw);
        if (strict && triangles.Length == 0)
        {
            throw new InvalidDataException(
                "THAW Xbox 360 skin index stream contains no usable strip triangles");
        }

        return triangles;
    }

    /// <summary>
    ///     Degenerate triangle strips, the same shape the little-endian THAW reader
    ///     produces: alternate winding per step, drop degenerate joins, and treat
    ///     0x7FFF as an explicit restart.
    /// </summary>
    private static ushort[] Triangulate(ushort[] strip)
    {
        var triangles = new List<ushort>();
        var start = 0;

        for (var i = 0; i <= strip.Length; i++)
        {
            if (i != strip.Length && strip[i] != StripRestart)
            {
                continue;
            }

            for (var f = start + 2; f < i; f++)
            {
                var even = (f - start) % 2 == 0;
                var i0 = strip[f - 2];
                var i1 = even ? strip[f - 1] : strip[f];
                var i2 = even ? strip[f] : strip[f - 1];
                if (i0 == i1 || i1 == i2 || i0 == i2)
                {
                    continue;
                }

                triangles.Add(i0);
                triangles.Add(i1);
                triangles.Add(i2);
            }

            start = i + 1;
        }

        return triangles.ToArray();
    }

    /// <summary>10/10/10/2 packed unit vector, the Xenos/RSX normal encoding.</summary>
    private static Vector3 UnpackNormal(uint packed)
    {
        static float Component(uint value)
        {
            var raw = (int)(value & 0x3FF);
            if (raw >= 512)
            {
                raw -= 1024;
            }

            return raw / 511f;
        }

        var v = new Vector3(Component(packed), Component(packed >> 10), Component(packed >> 20));
        return v.LengthSquared() > 0 ? Vector3.Normalize(v) : Vector3.UnitY;
    }

    // ── Big-endian primitives ───────────────────────────────────────────────

    private static void RequireRange(int length, long offset, long size, string what)
    {
        if (offset < 0 || size < 0 || offset > length || size > length - offset)
        {
            throw new InvalidDataException($"{what} lies outside the file");
        }
    }

    private static int ResolvePointer(
        int length,
        int scene,
        uint pointer,
        int prefix,
        long size,
        string what)
    {
        if (pointer is 0 or uint.MaxValue)
        {
            throw new InvalidDataException($"{what} pointer is missing");
        }

        var offset = scene + pointer + prefix;
        RequireRange(length, offset, size, what);
        return checked((int)offset);
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static bool IsFinite(Vector4 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y)
                                       && float.IsFinite(value.Z) && float.IsFinite(value.W);
    }

    private static uint ReadUInt32(byte[] d, int o)
    {
        return BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(o));
    }

    private static int ReadInt32(byte[] d, int o)
    {
        return BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(o));
    }

    private static ushort ReadUInt16(byte[] d, int o)
    {
        return BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(o));
    }

    private static float ReadSingle(byte[] d, int o)
    {
        return BinaryPrimitives.ReadSingleBigEndian(d.AsSpan(o));
    }

    private static Vector3 ReadVec3(byte[] d, int o)
    {
        return new Vector3(ReadSingle(d, o), ReadSingle(d, o + 4), ReadSingle(d, o + 8));
    }

    /// <summary>
    ///     The four bytes at sMesh+0x18 state where the non-position components
    ///     live inside the vertex, so the layout is read from the file rather than
    ///     hardcoded: non-skinned meshes carry <c>0c 10 18 14</c> and skinned ones
    ///     <c>14 18 20 1c</c>. A component whose offset falls outside the stride is
    ///     simply absent.
    /// </summary>
    private readonly record struct VertexDeclaration(int Normal, int Tangent, int TexCoord, int Color)
    {
        public static readonly VertexDeclaration ThawSkin = new(0x14, 0x18, 0x20, 0x1C);

        public static VertexDeclaration Read(byte[] data, int offset)
        {
            static int Slot(byte value)
            {
                return value == 0xFF ? -1 : value;
            }

            return new VertexDeclaration(
                Slot(data[offset]), Slot(data[offset + 1]),
                Slot(data[offset + 2]), Slot(data[offset + 3]));
        }
    }

    /// <summary>
    ///     Where the sector, geometry and mesh tables live inside the CScene object.
    ///     Project 8 and Proving Ground moved these, so a file whose tables do not
    ///     resolve is reported as an unsupported revision instead of being read at
    ///     the wrong offsets.
    /// </summary>
    private readonly record struct SceneLayout(int SectorCount, int SectorTable, int GeomTable, int MeshTable)
    {
        public static bool TryResolve(byte[] data, int scene, out SceneLayout layout)
        {
            layout = default;
            if (scene < 0 || scene > data.Length - 0x90)
            {
                return false;
            }

            var count = ReadInt32(data, scene + 0x78);
            if (count <= 0 || count > 4096)
            {
                return false;
            }

            var sectorTable = (long)scene + ReadInt32(data, scene + 0x7C);
            var geomTable = (long)scene + ReadInt32(data, scene + 0x80);
            var meshTable = (long)scene + ReadInt32(data, scene + 0x8C);
            if (sectorTable < scene || sectorTable > data.Length ||
                geomTable < scene || geomTable > data.Length ||
                meshTable < scene || meshTable > data.Length)
            {
                return false;
            }

            layout = new SceneLayout(
                count,
                checked((int)sectorTable),
                checked((int)geomTable),
                checked((int)meshTable));
            return true;
        }
    }
}

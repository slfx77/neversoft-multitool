using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original THAW Xen v3 source passes and the bounded slot-zero diffuse projection.</summary>
internal static class ThawXenV3MaterialTable
{
    private const int ThawV3MaterialHeaderSize = 0x10;
    private const int ThawV3MaterialRecordSize = 0x1DC;
    private const int ThawV3MaterialSlotCount = 6;

    internal static XbxMaterial[] Read(byte[] data, bool allowTableExtensions = false)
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
        if (listSize < expectedListSize || (!allowTableExtensions && listSize != expectedListSize))
        {
            throw new InvalidDataException(
                $"THAW Xbox 360 v3 material list size {listSize} does not equal " +
                $"0x10 + {materialCount} * 0x1DC");
        }

        // Rigid world scenes append opaque animation/wibble data after the fixed
        // records. Bound the complete declared extent; do not treat that tail as
        // more materials or claim to execute its shader behavior. The container
        // reader separately requires BABEFACE exactly at the declared end.
        RequireRange(data.Length, listOffset, listSize,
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
            var invalidPassIndex = Array.FindIndex(sourcePasses,
                static pass => pass.IsColorPass && !IsFinite(pass.Color));
            if (invalidPassIndex >= 0)
            {
                throw new InvalidDataException(
                    $"THAW Xbox 360 v3 material 0x{checksum:X8} pass " +
                    $"{sourcePasses[invalidPassIndex].SourceIndex} has a non-finite color");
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
                        // Keep packed v3 words out of the legacy PC/Xbox compositor.
                        // The park projection reads the original slot from sourceInfo.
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

    private static void RequireRange(int length, long offset, long size, string what)
    {
        if (offset < 0 || size < 0 || offset > length || size > length - offset)
        {
            throw new InvalidDataException($"{what} lies outside the file");
        }
    }

    private static bool IsFinite(Vector4 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y)
                                       && float.IsFinite(value.Z) && float.IsFinite(value.W);
    }
}

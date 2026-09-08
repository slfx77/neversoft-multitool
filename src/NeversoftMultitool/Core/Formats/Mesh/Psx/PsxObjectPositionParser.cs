using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Parses Object Position entries from PSX files to provide world-space placement for DDM objects.
/// </summary>
public static class PsxObjectPositionParser
{
    private const int HeaderSize = 12;
    private const int EntrySize = 36;
    private const float FixedPointDivisor = 4096.0f;

    /// <summary>
    ///     Parses all Object Position entries from a PSX file.
    ///     Returns null if the file is not a valid PSX file.
    /// </summary>
    public static List<PsxObjectPosition>? ParsePositions(string psxFilePath)
    {
        using var stream = File.OpenRead(psxFilePath);
        if (stream.Length - stream.Position < HeaderSize)
        {
            return null;
        }

        using var reader = new BinaryReader(stream);

        var magic = reader.ReadBytes(4);
        if (!PsxLibrary.IsValidMagic(magic))
        {
            return null;
        }

        reader.ReadUInt32(); // ptrMeta — not needed for positions
        var objectCount = reader.ReadUInt32();

        var objectTableSize = (long)objectCount * EntrySize;
        if (objectCount > int.MaxValue || objectTableSize > stream.Length - stream.Position)
        {
            return null;
        }

        var positions = new List<PsxObjectPosition>((int)objectCount);

        for (var i = 0; i < objectCount; i++)
        {
            var entry = reader.ReadBytes(EntrySize);
            if (entry.Length != EntrySize)
            {
                return null;
            }

            // Int32 fixed-point positions at byte offsets 4, 8, 12
            var rawX = BitConverter.ToInt32(entry, 4);
            var rawY = BitConverter.ToInt32(entry, 8);
            var rawZ = BitConverter.ToInt32(entry, 12);

            // Mesh index at byte offset 22
            var meshIndex = BitConverter.ToUInt16(entry, 22);

            positions.Add(new PsxObjectPosition(
                rawX / FixedPointDivisor,
                rawY / FixedPointDivisor,
                rawZ / FixedPointDivisor,
                meshIndex));
        }

        return positions;
    }
}

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Playable skaters sharing the S3D v11 rider, identified by their original stat records.</summary>
public static class GbaS3DProRoster
{
    public const int RecordSize = 0x30;
    private const uint RomBase = 0x08000000;

    public sealed record Pro(int Index, string Name, int RecordOffset, int ModelOffset, uint FaceGroupMask, byte PartMask)
    {
        /// <summary>Applies the player descriptor's enabled parts and the selected outfit's triangle groups.</summary>
        public bool DrawsFace(GbaS3DModel.Face face) => (uint)face.Part < 8 && face.Group < 32 &&
            (PartMask & (1 << face.Part)) != 0 && (FaceGroupMask & (1u << face.Group)) != 0;
    }

    public static IReadOnlyList<Pro> Read(ReadOnlySpan<byte> rom)
    {
        var page = GbaS3DRiderTexturePage.Locate(rom);
        // The player constructors at 08004320 / 0800448E / 08004B56 use the same
        // index for this stat table (stride 48) and the pro outfit/deck selection.
        // Read the original table pointer and the rider descriptor's mesh pointer.
        var (rosterPointer, count, riderPointer) = page?.GameCode switch
        {
            "BTOE" => (0x43D4, 17, 0x5BE50),
            "B2TE" => (0x4564, 10, 0x71124),
            "BH9E" => (0x4C38, 8, 0x69AB4),
            _ => (0, 0, 0)
        };
        if (page == null || count == 0)
        {
            return [];
        }

        var table = ReadPointer(rom, rosterPointer, count * RecordSize);
        var model = ReadPointer(rom, riderPointer, GbaS3DModel.HeaderSize);
        if (table < 0 || model < 0 || ReadPartMask(rom, riderPointer) is not { } partMask ||
            !rom.Slice(model, 4).SequenceEqual("S3D\x0B"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(rom[(model + 12)..]) != GbaS3DModel.HeaderSize)
        {
            return [];
        }

        List<Pro> pros = [];
        for (var index = 0; index < count; index++)
        {
            var offset = table + index * RecordSize;
            var name = ReadName(rom, offset);
            if (name == null || !IsUnique(rom, table, count, offset) ||
                GbaS3DRiderTexturePage.ReadOption(rom, page, page.ProSlot, index) is not { Parts.Count: > 0 } outfit ||
                GbaS3DRiderTexturePage.ReadDeckEntry(rom, page, index) == null)
            {
                continue;
            }

            // The pro branch ORs option word +8 into the initially zero job mask. Each triangle's
            // little-endian group at +10 selects a bit (0801C630 / 080234A8 / 080232C8).
            pros.Add(new Pro(index, name, offset, model, outfit.FaceGroupMask, partMask));
        }

        return pros;
    }

    private static byte? ReadPartMask(ReadOnlySpan<byte> rom, int descriptor)
    {
        // The model constructor copies this descriptor. THUG 0801CE16 enables the listed
        // slots; 0801C44A skips disabled ones. A game may name a slot empty in its model.
        byte mask = 0;
        for (var slot = 0; slot < 8; slot++)
        {
            var field = descriptor + 8 + slot * sizeof(int);
            if (field > rom.Length - sizeof(int)) return null;
            var part = BinaryPrimitives.ReadInt32LittleEndian(rom[field..]);
            if (part == -1) return mask;
            if ((uint)part >= 8) return null;
            mask |= (byte)(1 << part);
        }
        return mask;
    }

    public static Pro? TryResolve(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        if (record.Length != RecordSize)
        {
            return null;
        }

        foreach (var pro in Read(rom))
        {
            if (rom.Slice(pro.RecordOffset, RecordSize).SequenceEqual(record))
            {
                return pro;
            }
        }

        return null;
    }

    private static bool IsUnique(ReadOnlySpan<byte> rom, int table, int count, int offset)
    {
        var record = rom.Slice(offset, RecordSize);
        for (var other = table; other < table + count * RecordSize; other += RecordSize)
        {
            if (other != offset && record.SequenceEqual(rom.Slice(other, RecordSize)))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ReadName(ReadOnlySpan<byte> rom, int offset)
    {
        var start = ReadPointer(rom, offset, 1);
        if (start < 0)
        {
            return null;
        }

        var bytes = rom.Slice(start, Math.Min(rom.Length - start, 64));
        var end = bytes.IndexOf((byte)0);
        return end > 0 && !bytes[..end].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)
            ? Encoding.ASCII.GetString(bytes[..end])
            : null;
    }

    private static int ReadPointer(ReadOnlySpan<byte> rom, int field, int size)
    {
        if (field > rom.Length - sizeof(uint))
        {
            return -1;
        }

        var address = BinaryPrimitives.ReadUInt32LittleEndian(rom[field..]);
        if (address < RomBase || (long)(address - RomBase) + size > rom.Length)
        {
            return -1;
        }

        return (int)(address - RomBase);
    }
}

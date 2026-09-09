using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps1ScreenCatalog
{
    private static IEnumerable<OwnerBinding> ReadOwnerBindings(byte[] rom)
    {
        // These are source-selected script paths, not byte-pattern candidates.
        // 6:4E04,544C,56AC are bounded 4/5/3-entry script pointer arrays.
        // Other roots come from immediate DE values at calls/tail calls to 1D35.
        // Native map callbacks select either a literal BC high byte, or C30B+27.
        (int Map, int Root, int MapCommand, int Native, int NativeCall, int Transfer, int Palette)[] scripts =
        [
            (3, 0x1ADBF, 0x1ADD1, 0, 0, 0x1ADCB, 0x1ADD9),
            (5, 0x18D21, 0x18D33, 0, 0, 0x18D2D, 0x18D38),
            (21, 0x2508, 0x250F, 0, 0, 0x250C, 0x2514),
            (22, 0x25FA, 0x2607, 0, 0, 0x2604, 0x260C),
            (24, 0x19106, 0, 0x1914D, 0x1911C, 0x19112, 0x19122),
            (27, 0x17903, 0, 0x17934, 0x17918, 0x17914, 0x17920),
            (28, 0x17903, 0, 0x17934, 0x17918, 0x17914, 0x17920),
            (29, 0x2796, 0x27A6, 0, 0, 0x27A2, 0x27AB),
            (30, 0x18E2E, 0x18E3E, 0, 0, 0x18E38, 0x18E45),
            (31, 0x18E72, 0x18E82, 0, 0, 0x18E7C, 0x18E89),
            (32, 0x18E50, 0x18E60, 0, 0, 0x18E5A, 0x18E67),
            (33, 0x18DC6, 0x18DDC, 0, 0, 0x18DD7, 0x18DE1),
            (33, 0x18E0C, 0x18E1C, 0, 0, 0x18E16, 0x18E23),
            (34, 0x193CD, 0x193E1, 0, 0, 0x193DC, 0x193E6),
            (34, 0x19456, 0x19466, 0, 0, 0x19460, 0x19470),
            (35, 0x1947B, 0x1948A, 0, 0, 0x19485, 0x19494),
            (36, 0x1949F, 0x194AF, 0, 0, 0x194A9, 0x194B9),
            (37, 0x194C4, 0x194D4, 0, 0, 0x194CE, 0x194DE),
            (38, 0x194E9, 0x194F9, 0, 0, 0x194F3, 0x19503),
            (39, 0x19EC2, 0, 0x19EEE, 0x19ED6, 0x19ECE, 0x19EE1),
            (40, 0x19767, 0, 0x197A0, 0x19779, 0x19771, 0x19789),
            (41, 0x1A5C9, 0, 0x1A63E, 0x1A5DA, 0x1A5D5, 0x1A5E4),
            (42, 0x1A5F2, 0, 0x1A643, 0x1A603, 0x1A5FE, 0x1A60D),
            (43, 0x1A938, 0, 0x1A9D0, 0x1A949, 0x1A944, 0x1A953),
            (44, 0x1A961, 0, 0x1A9D5, 0x1A972, 0x1A96D, 0x1A97C),
            (45, 0x1A9AD, 0x1A9BD, 0, 0, 0x1A9B9, 0x1A9C2),
            (46, 0x1A2A3, 0x1A2B3, 0, 0, 0x1A2AF, 0x1A2B8),
            (46, 0x1A61B, 0x1A62B, 0, 0, 0x1A627, 0x1A630),
            (46, 0x1A98A, 0x1A99A, 0, 0, 0x1A996, 0x1A99F),
            (47, 0x1A71E, 0x1A72C, 0, 0, 0x1A728, 0x1A735),
            (47, 0x1AC08, 0, 0x1AC2E, 0x1AC16, 0x1AC12, 0x1AC20),
            (48, 0x19FC2, 0, 0x19FEB, 0x19FD2, 0x19FCE, 0x19FDA),
            (49, 0x1A30E, 0, 0x1A331, 0x1A31E, 0x1A31A, 0x1A324),
            (50, 0x1ADEE, 0x1AE10, 0, 0, 0x1AE07, 0x1AE15),
            (50, 0x1ADE4, 0x1AE10, 0, 0, 0x1AE07, 0x1AE15),
            (50, 0x1ADF6, 0x1AE10, 0, 0, 0x1AE07, 0x1AE15),
            (51, 0x1ADEE, 0x1AE26, 0, 0, 0x1AE07, 0x1AE2B),
            (51, 0x1ADE4, 0x1AE26, 0, 0, 0x1AE07, 0x1AE2B),
            (51, 0x1ADF6, 0x1AE26, 0, 0, 0x1AE07, 0x1AE2B),
            (52, 0x1ADEE, 0x1AE3C, 0, 0, 0x1AE07, 0x1AE41),
            (52, 0x1ADE4, 0x1AE3C, 0, 0, 0x1AE07, 0x1AE41),
            (52, 0x1ADF6, 0x1AE3C, 0, 0, 0x1AE07, 0x1AE41),
            (53, 0x1964C, 0x19660, 0, 0, 0x1965B, 0x19665),
            (53, 0x196B2, 0x196C2, 0, 0, 0x196BC, 0x196CC),
            (54, 0x196D7, 0x196E7, 0, 0, 0x196E1, 0x196F1),
            (55, 0x196FC, 0x1970C, 0, 0, 0x19706, 0x19716),
            (56, 0x2796, 0x27BF, 0, 0, 0x27BC, 0x27C4),
            (57, 0x2796, 0x27D8, 0, 0, 0x27D5, 0x27DD)
        ];
        foreach (var item in scripts)
        {
            var evidence = new List<SourceEvidence>();
            byte addend = 0, destination = 0;
            var kind = "scriptMap";
            if (item.MapCommand != 0)
            {
                if (rom[item.MapCommand] != 0x10 || rom[item.MapCommand + 1] != item.Map ||
                    rom[item.MapCommand + 4] != 0)
                {
                    throw new InvalidDataException("THPS1 static map script selector is inconsistent");
                }

                evidence.Add(CreateEvidence(rom, "mapCommand", item.MapCommand, 5));
                destination = rom[item.MapCommand + 2];
                addend = rom[item.MapCommand + 3];
            }
            else
            {
                if (rom[item.NativeCall] != 0x24 || U16(rom, item.NativeCall + 1) != 0x4000 + item.Native % 0x4000)
                {
                    throw new InvalidDataException("THPS1 native map callback is inconsistent");
                }

                evidence.Add(CreateEvidence(rom, "nativeMapCall", item.NativeCall, 3));
                if (item.Native == 0x17934)
                {
                    kind = "nativeMapFromBoolean";
                    if (!rom.AsSpan(item.Native, 6).SequenceEqual(new byte[] { 0xFA, 0x0B, 0xC3, 0xC6, 0x1B, 0x47 }) ||
                        item.Map is < 27 or > 28)
                    {
                        throw new InvalidDataException("THPS1 boolean map selector is inconsistent");
                    }

                    evidence.Add(CreateEvidence(rom, "C30BPlus27MapSelector", item.Native, 13));
                }
                else
                {
                    kind = "nativeLiteralMap";
                    if (rom[item.Native] != 1 || rom[item.Native + 1] != 0 || rom[item.Native + 2] != item.Map)
                    {
                        throw new InvalidDataException("THPS1 literal native map selector is inconsistent");
                    }

                    evidence.Add(CreateEvidence(rom, "nativeMapSelector", item.Native, 8));
                }
            }

            if (rom[item.Transfer] != 0x0E || rom[item.Palette] != 0x12)
            {
                throw new InvalidDataException("THPS1 transfer or palette script selector is inconsistent");
            }

            var count = rom[item.Transfer + 1];
            evidence.Add(CreateEvidence(rom, "transferCommand", item.Transfer, count + 2));
            evidence.Add(CreateEvidence(rom, "paletteCommand", item.Palette, 6));
            yield return new OwnerBinding(item.Map, item.MapCommand == 0 ? null : item.MapCommand, item.Transfer,
                item.Palette,
                item.Transfer + 2, count, item.Palette + 4, false, addend, destination, kind, item.Root, null,
                item.Native == 0x17934 ? item.Map - 27 : null, Array.AsReadOnly(evidence.ToArray()));
        }

        // 5:4478 and44B3 share C337 (outer) and C41F (inner). Pointer tables
        // have 11 entries before their minimum targets; each target has five
        // records. Transfer entries have stride4, maps stride1, palettes stride2.
        for (var outer = 0; outer < 11; outer++)
        {
            for (var inner = 0; inner < 5; inner++)
            {
                var transferField = 0x145A5 + outer * 2;
                var mapField = 0x1460B + outer * 2;
                var paletteField = 0x14635 + outer * 2;
                var transferOffset = ResolveRomOffset(5, U16(rom, transferField), 20) + inner * 4;
                var mapOffset = ResolveRomOffset(5, U16(rom, mapField), 5) + inner;
                var paletteOffset = ResolveRomOffset(5, U16(rom, paletteField), 10) + inner * 2;
                SourceEvidence[] evidence =
                [
                    CreateEvidence(rom, "transferArrayPointer", transferField, 2), CreateEvidence(rom, "mapArrayPointer", mapField, 2),
                CreateEvidence(rom, "paletteArrayPointer", paletteField, 2),
                CreateEvidence(rom, "transferIndices", transferOffset, 4),
                CreateEvidence(rom, "mapIndex", mapOffset, 1), CreateEvidence(rom, "paletteIndices", paletteOffset, 2)
                ];
                yield return new OwnerBinding(rom[mapOffset], null, null, null, transferOffset, 4, paletteOffset, true, 0,
                    0,
                    "correlatedNativeTables", null, outer, inner, Array.AsReadOnly(evidence));
            }
        }
    }

    private static SelectorContext ReadContext(byte[] rom, byte[] tiles, byte[] attributes, OwnerBinding binding)
    {
        var transfers = new List<Transfer>();
        var ownerBytes = Enumerable.Repeat(-1, 16384).ToArray();
        var vram = new byte[16384];
        for (var index = 0; index < binding.TransferValueCount; index++)
        {
            var value = rom[binding.TransferValuesOffset + index];
            if (value == 0 && binding.SkipZeroTransfers)
            {
                continue;
            }

            var transfer = ReadTransfer(rom, value);
            transfers.Add(transfer);
            var target = transfer.VramBank * 8192 + transfer.VramAddress - 0x8000;
            ownerBytes.AsSpan(target, transfer.Bytes).Fill(transfer.Index);
            rom.AsSpan(transfer.RomOffset, transfer.Bytes).CopyTo(vram.AsSpan(target));
        }

        var paletteIndex = rom[binding.PaletteIndexOffset];
        if (paletteIndex >= PaletteCount)
        {
            throw new InvalidDataException("THPS1 palette selector exceeds its table");
        }

        var pointerOffset = PaletteTable + paletteIndex * 2;
        var paletteAddress = U16(rom, pointerOffset);
        var paletteOffset = ResolveRomOffset(4, paletteAddress, 64);
        var palette = new Palette(paletteIndex, pointerOffset, paletteAddress, paletteOffset,
            Hash(rom.AsSpan(paletteOffset, 64)));
        using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        content.AppendData(rom.AsSpan(paletteOffset, 64));
        var used = new SortedSet<int>();
        for (var cell = 0; cell < tiles.Length; cell++)
        {
            var tile = unchecked((byte)(tiles[cell] + binding.Addend));
            var address = ((attributes[cell] & 8) == 0 ? 0 : 8192) + 4096 + unchecked((sbyte)tile) * 16;
            var owner = ownerBytes[address];
            if (owner < 0 || ownerBytes.AsSpan(address, 16).ContainsAnyExcept(owner))
            {
                throw new InvalidDataException("THPS1 background references a tile without a proven transfer owner");
            }

            used.Add(owner);
            content.AppendData(vram.AsSpan(address, 16));
        }

        return new SelectorContext(binding.Kind, binding.Root, binding.Outer, binding.Inner, binding.Evidence,
            Array.AsReadOnly(transfers.ToArray()), Array.AsReadOnly(used.ToArray()), palette,
            Convert.ToHexStringLower(content.GetHashAndReset()));
    }

    private static SourceEvidence CreateEvidence(byte[] rom, string role, int offset, int bytes)
    {
        return new SourceEvidence(role, offset, Convert.ToHexStringLower(rom.AsSpan(offset, bytes)));
    }

    private sealed record OwnerBinding(
        int MapIndex,
        int? MapCommand,
        int? TransferCommand,
        int? PaletteCommand,
        int TransferValuesOffset,
        int TransferValueCount,
        int PaletteIndexOffset,
        bool SkipZeroTransfers,
        byte Addend,
        byte Destination,
        string Kind,
        int? Root,
        int? Outer,
        int? Inner,
        IReadOnlyList<SourceEvidence> Evidence);
}

using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps2ScreenCatalog
{
    private static readonly int[] CompressedMenuUploadOrder = [21, 22, 20, 23];

    // These literal source paths were established by the native script and
    // selector consumers, not by finding images that happen to look plausible.
    // tools/research/gbc/thps2_screens.py retains the independent census/oracle.
    private static IEnumerable<OwnerBinding> ReadOwnerBindings(byte[] rom)
    {
        (int Map, int Root, int MapCommand, int PaletteCommand, int[] Transfers)[] direct =
        [
            (2, 0x2005, 0x200D, 0x2012, [0x2009]),
            (11, 0x20CD, 0x20E3, 0x20E8, [0x20DF]),
            (12, 0x20CD, 0x2101, 0x2106, [0x20DF, 0x20FE]),
            (13, 0x20CD, 0x2120, 0x2125, [0x20DF, 0x20FE, 0x211D]),
            (15, 0x11B4F, 0x11B6A, 0x11B6F, [0x11B67]),
            (16, 0x11B4F, 0x11B86, 0x11B8B, [0x11B67]),
            (17, 0x11B4F, 0x11BA2, 0x11BA7, [0x11B67]),
            (42, 0x11B4F, 0x11BBE, 0x11BC3, [0x11B67]),
            (43, 0x11B4F, 0x11BDA, 0x11BDF, [0x11B67]),
            (44, 0x11B4F, 0x11BF6, 0x11BFB, [0x11B67]),
            (41, 0x11DA5, 0x11DBB, 0x11DC5, [0x11DB2, 0x11DB7]),
            (32, 0x11DA5, 0x11DC0, 0x11DC5, [0x11DB2, 0x11DB7]),
            (28, 0x18730, 0x18747, 0x1874E, [0x1873D, 0x18742]),
            (31, 0x18CC3, 0x18CDB, 0x18CE2, [0x18CD0, 0x18CD6]),
            (29, 0x19698, 0x196AE, 0x196B5, [0x196A4, 0x196A9]),
            (30, 0x19E27, 0x19E3F, 0x19E46, [0x19E34, 0x19E3A]),
            (10, 0x1A654, 0x1A679, 0x1A67E, [0x1A663, 0x1A66B, 0x1A671])
        ];
        foreach (var item in direct)
        {
            yield return ScriptBinding(rom, item.Map, item.Root, item.MapCommand, item.PaletteCommand, item.Transfers);
        }

        // C653 is wrapped over 0..7 at 4:5C97. Both transfer and map consumers
        // use that byte. 4:5ED7 replaces all 360 attributes with 04, retaining
        // the underlying ROM map bytes as a separate source artifact.
        for (var selector = 0; selector < 8; selector++)
        {
            var pair = 0x11EB0 + selector * 2;
            var binding = ScriptBinding(rom, 33 + selector, 0x11E68, null, 0x11E7F, []);
            yield return binding with
            {
                Selector = selector,
                AttributeOverride = 4,
                Operations = [new Operation(rom[pair], null), new Operation(rom[pair + 1], null)],
                Evidence =
                [
                    .. binding.Evidence,
                    CreateEvidence(rom, 0x11C97, 0x1B, "selector-domain0..7"),
                    CreateEvidence(rom, 0x11E93, 0x1D, "transfer-consumer"),
                    CreateEvidence(rom, pair, 2, "correlated-transfer-pair"),
                    CreateEvidence(rom, 0x11EC9, 14, "map-selector-plus33"),
                    CreateEvidence(rom, 0x11ED7, 28, "authored-attribute-override04")
                ]
            };
        }

        (int Map, int Root, int NativeMap, int Palette, int[] Transfers)[] templates =
        [
            (18, 0x1AE1D, 0x1AE4C, 0x1AE3F, [0x1AE29, 0x1AE2F]),
            (19, 0x1A974, 0x1A9E0, 0x1A99E, [0x1A980, 0x1A986])
        ];
        foreach (var item in templates)
        {
            var native = rom.AsSpan(item.NativeMap, 8);
            if (native[0] != 1 || native[1] != 0 || native[2] != item.Map ||
                !native[3..].SequenceEqual(new byte[] { 0x16, 0, 0xCD, 0x12, 0x0A }))
            {
                throw new InvalidDataException("THPS2 native template submission differs from its source binding");
            }

            var binding = ScriptBinding(rom, item.Map, item.Root, null, item.Palette, item.Transfers);
            yield return binding with
            {
                Mode = 2,
                Layer = "authored template before source-driven text/widget overlays",
                Evidence = [.. binding.Evidence, CreateEvidence(rom, item.NativeMap, 8, "literal-native-map-submit")]
            };
        }

        // The two zero-address descriptors consume WRAM2:D000 immediately
        // after the explicit compressed selectors. Preserve even the final
        // unreferenced OBJ upload, in its original order.
        foreach (var map in new[] { 7, 8 })
        {
            var binding = ScriptBinding(rom, map, 0x18530, map == 7 ? 0x1853B : 0x18542,
                0x1854D, [0x18553, 0x18559, 0x18561]);
            if (rom[0x18557] != 0x2C || rom[0x18558] != 0 || rom[0x1855F] != 0x2C || rom[0x18560] != 3 ||
                !binding.Operations.Select(operation => operation.TransferIndex).SequenceEqual(CompressedMenuUploadOrder))
            {
                throw new InvalidDataException("THPS2 compressed menu upload order differs from its source binding");
            }

            yield return binding with
            {
                TransferCommand = 0x18553,
                Operations =
                [
                    binding.Operations[0], binding.Operations[1],
                    new Operation(20, 0x18559, 0, 0x18557), new Operation(23, 0x18561, 3, 0x1855F)
                ],
                Layer = "authored rectangle before selected portrait and widget overlays",
                Evidence =
                [
                    .. binding.Evidence,
                    CreateEvidence(rom, 0x1853B, 0x29, "ordered-script-map-palette-raw-and-compressed-transfers"),
                    CreateEvidence(rom, 0x08CC, 0x31, "zero-source-WRAM2-upload-consumer"),
                    CreateEvidence(rom, 0x3502, 0x4F, "compressed-selector-consumer")
                ]
            };
        }

        // 6:4BE2 seeds C666 with seven values 0..6; 4AA4 copies the selected
        // value to C5F6; 745D adds 21 and submits the mode-2 template.
        for (var selector = 0; selector < 7; selector++)
        {
            var binding = ScriptBinding(rom, 21 + selector, 0x1B412, null, 0x1B425, [0x1B421]);
            yield return binding with
            {
                Selector = selector,
                Mode = 2,
                Layer = "authored template before source-driven text/progress overlays",
                Evidence =
                [
                    .. binding.Evidence,
                    CreateEvidence(rom, 0x18BE2, 13, "level-selector-values0..6"),
                    CreateEvidence(rom, 0x18A9E, 14, "selected-level-id"),
                    CreateEvidence(rom, 0x1B45D, 17, "map-selector-plus21"),
                    CreateEvidence(rom, 0x1B421, 18, "script-transfer-palette-map-order")
                ]
            };
        }
    }

    private static OwnerBinding ScriptBinding(byte[] rom, int map, int root, int? mapCommand,
        int paletteCommand, int[] transferCommands)
    {
        byte addend = 0, destination = 0, mode = 0;
        var evidence = ScriptEvidence(rom, root).ToList();
        if (mapCommand is { } at)
        {
            if (rom[at] != 0x10 || rom[at + 1] != map || rom[at + 4] == 1)
            {
                throw new InvalidDataException("THPS2 script map command differs from its source binding");
            }

            destination = rom[at + 2];
            addend = rom[at + 3];
            mode = rom[at + 4];
            evidence.Add(CreateEvidence(rom, at, 5, "script-map-command"));
        }

        if (rom[paletteCommand] != 0x12 || rom[paletteCommand + 4] >= PaletteCount)
        {
            throw new InvalidDataException("THPS2 script palette command has no ROM palette binding");
        }

        evidence.Add(CreateEvidence(rom, paletteCommand, 6, "script-palette-command"));
        var operations = new List<Operation>();
        foreach (var command in transferCommands)
        {
            if (rom[command] != 0x0E || rom[command + 1] == 0)
            {
                throw new InvalidDataException("THPS2 script transfer list differs from its source binding");
            }

            var count = rom[command + 1];
            evidence.Add(CreateEvidence(rom, command, count + 2, "script-transfer-command"));
            for (var index = 0; index < count; index++)
            {
                operations.Add(new Operation(rom[command + 2 + index], command));
            }
        }

        return new OwnerBinding(map, root, null, mapCommand, transferCommands.Length == 0 ? null : transferCommands[^1],
            paletteCommand, addend, destination, mode, null, "authored rectangle before live scene overlays",
            transferCommands, operations.ToArray(), evidence.ToArray());
    }

    private static IEnumerable<SourceEvidence> ScriptEvidence(byte[] rom, int root)
    {
        (int End, int[] Selections) source = root switch
        {
            0x2005 => (0x201D, [0x1FF9]),
            0x20CD => (0x213B, [0x202B]),
            0x11B4F => (0x11C0D, [0x11B36]),
            0x11DA5 => (0x11DDD, [0x11C34]),
            0x11E68 => (0x11E8A, [0x11C7D]),
            0x18530 => (0x18575, [0x183DE]),
            0x18730 => (0x1876E, [0x186A1]),
            0x18CC3 => (0x18CF9, [0x189DD]),
            0x19698 => (0x196CB, [0x194CA]),
            0x19E27 => (0x19E5A, [0x19D5B]),
            0x1A654 => (0x1A691, [0x1A579]),
            0x1A974 => (0x1A9B0, [0x1A82A]),
            0x1AE1D => (0x1AE4C, [0x1AAB7]),
            0x1B412 => (0x1B441, [0x1B3DF, 0x1B4AC]),
            _ => throw new InvalidDataException("THPS2 display script has no verified selection path")
        };
        foreach (var selection in source.Selections)
        {
            var address = root < 0x4000 ? root : 0x4000 + root % 0x4000;
            if (rom[selection] != 0x11 || U16(rom, selection + 1) != address ||
                rom[selection + 3] != 0xCD || U16(rom, selection + 4) != 0x190A)
            {
                throw new InvalidDataException("THPS2 literal script selection differs from its source binding");
            }

            yield return CreateEvidence(rom, selection, 6, "literal-script-selection");
        }

        yield return CreateEvidence(rom, root, source.End - root, "complete-display-script");
        if (root == 0x20CD)
        {
            yield return CreateEvidence(rom, 0x213B, 0x14, "graphics-preserving-wait-callback");
        }

        if (root == 0x11B4F)
        {
            yield return CreateEvidence(rom, 0x11C0D, 0x19, "graphics-preserving-wait-callback");
        }
    }

    private static SelectorContext ReadContext(byte[] rom, byte[] tiles, byte[] attributes, OwnerBinding binding,
        Palette[] palettes, CompressedResource[] resources, Dictionary<int, byte[]> decoded)
    {
        var palette = palettes[rom[binding.PaletteCommand + 4]];
        if (palette.RomOffset is not { } paletteOffset)
        {
            throw new InvalidDataException("THPS2 image palette is runtime memory");
        }

        var vram = new byte[16384];
        var owners = new int[16384];
        Array.Fill(owners, -1);
        var uploads = new List<Upload>();
        foreach (var operation in binding.Operations)
        {
            var compressed = operation.Compression is { } selector
                ? resources.Single(resource => resource.Index == selector)
                : null;
            var transfer = ReadTransfer(rom, operation.TransferIndex, compressed, decoded);
            uploads.Add(
                new Upload(uploads.Count, operation.Command, operation.CompressionCommand, transfer, compressed));
            var target = transfer.VramBank * 8192 + transfer.VramAddress - 0x8000;
            TransferBytes(rom, decoded, transfer).CopyTo(vram.AsSpan(target));
            owners.AsSpan(target, transfer.Bytes).Fill(transfer.Index);
        }

        using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        content.AppendData(rom.AsSpan(paletteOffset, 64));
        var referenced = new SortedSet<int>();
        for (var index = 0; index < tiles.Length; index++)
        {
            var tile = unchecked((sbyte)(tiles[index] + binding.Addend));
            var address = ((attributes[index] >> 3) & 1) * 8192 + 4096 + tile * 16;
            var owner = owners[address];
            if (owner < 0 || owners.AsSpan(address, 16).ContainsAnyExcept(owner))
            {
                throw new InvalidDataException(
                    "THPS2 image references a tile without one complete source upload owner");
            }

            referenced.Add(owner);
            content.AppendData(vram.AsSpan(address, 16));
        }

        return new SelectorContext(
            (binding.Selector, binding.MapCommand) switch
            {
                (not null, _) => "native-selector",
                (_, not null) => "display-script",
                _ => "native-template"
            },
            binding.Root, binding.Selector, Array.AsReadOnly(binding.TransferCommands),
            Array.AsReadOnly(binding.Evidence),
            uploads.AsReadOnly(), Array.AsReadOnly(referenced.ToArray()), palette,
            Convert.ToHexStringLower(content.GetHashAndReset()));
    }

    private static Transfer ReadTransfer(byte[] rom, int index, CompressedResource? compressed,
        Dictionary<int, byte[]> decoded)
    {
        if (index is < 0 or >= TransferCount)
        {
            throw new InvalidDataException("THPS2 transfer selector exceeds source table");
        }

        var offset = TransferTable + index * 6;
        var source = rom.AsSpan(offset, 6);
        var size = source[0] * 16;
        var bank = (byte)(source[1] & 127);
        var address = U16(source, 2);
        var destination = U16(source, 4);
        if (size == 0 || destination < 0x8000 || destination + size > 0x9800 || destination % 16 != 0)
        {
            throw new InvalidDataException("THPS2 image upload is outside the native tile range");
        }

        int? start = null;
        string hash;
        if (compressed is null)
        {
            start = ResolveRomOffset(bank, address, size);
            hash = Hash(rom.AsSpan(start.Value, size));
        }
        else
        {
            if (address != 0 || size > compressed.DecodedBytes || size != compressed.RequestedBytes)
            {
                throw new InvalidDataException("THPS2 WRAM upload lacks its complete source-bound decoder output");
            }

            hash = Hash(decoded[compressed.Index].AsSpan(0, size));
        }

        return new Transfer(index, offset, Convert.ToHexStringLower(source), bank, address, start, size,
            source[1] >> 7, destination, compressed is null ? "rom" : "decoded-WRAM2-D000", compressed?.Index, hash);
    }

    private static SourceEvidence CreateEvidence(byte[] rom, int offset, int size, string role)
    {
        return new SourceEvidence(role, offset, Convert.ToHexStringLower(rom.AsSpan(offset, size)));
    }

    private sealed record Operation(
        int TransferIndex,
        int? Command,
        int? Compression = null,
        int? CompressionCommand = null);

    private sealed record OwnerBinding(
        int MapIndex,
        int Root,
        int? Selector,
        int? MapCommand,
        int? TransferCommand,
        int PaletteCommand,
        byte Addend,
        byte Destination,
        byte Mode,
        byte? AttributeOverride,
        string Layer,
        int[] TransferCommands,
        Operation[] Operations,
        SourceEvidence[] Evidence);
}

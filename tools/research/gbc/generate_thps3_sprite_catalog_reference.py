"""Compact source metadata fixture for the immutable THPS3 sprite catalog.

Reads the exact ROM and the independently instruction/native-checked Python
census. Does not import or inspect production C# or its exports. Raster/art
fixtures remain in root's separately frozen GbcThps3Sprites.json.
"""
from __future__ import annotations

import argparse
import json
import struct
from pathlib import Path

import thps3_sprites as sprites


def generate(rom: bytes) -> dict:
    if len(rom) != 1048576 or sprites.sha(rom) != sprites.SHA:
        raise ValueError("Unverified THPS3 cartridge")
    census = sprites.source_census(rom)

    def source(offset: int, size: int) -> dict:
        bank, relative = divmod(offset, 16384)
        assert size > 0 and relative + size <= 16384
        data = rom[offset:offset + size]
        assert len(data) == size
        return dict(bank=bank, address=relative + (16384 if bank else 0),
                    romOffset=offset, bytes=size, sha256=sprites.sha(data))

    def far(bank: int, address: int, size: int) -> dict:
        assert 0x4000 <= address < address + size <= 0x8000
        return source(bank * 16384 + address - 0x4000, size)

    def table(role: str, offset: int, stride: int, count: int) -> dict:
        return dict(role=role, source=source(offset, stride * count),
                    recordBytes=stride, recordCount=count)

    def packed(raw: bytes) -> bytes:
        return b"".join(struct.pack("<H", color)
                        for palette in sprites.palette_words(raw) for color in palette)

    tables = [table("groupPaletteRoots", 0x3778, 3, 7),
              table("groupFrameRoots", 0x378D, 3, 7),
              table("sourceArtCompressionFlags", 0x37A2, 1, 5),
              table("playerPaletteRoots", 0xCFCF, 2, 9),
              table("initialPlayerGroupsForKnownCharacters", 0x8000, 1, 15)]
    groups, pointers, templates = [], bytearray(), bytearray()
    for group in census["groups"]:
        index = group["index"]
        group_source = far(group["tableBank"], group["tableAddress"], group["tableBytes"])
        tables.append(table(f"groupFrames_{index}", group_source["romOffset"], 3,
                            group["framePointerCount"]))
        palette = group["palette"]
        palette_result = dict(root=source(palette["rootOffset"], 3),
                              bank=palette["bank"], address=palette["address"])
        if index != 6:
            raw = bytes.fromhex(palette["hex"])
            palette_result.update(source=far(palette["bank"], palette["address"], len(raw)),
                                  rawHex=raw.hex(), count=palette["count"],
                                  packedHex=packed(raw[1:]).hex())
        result = dict(index=index, root=source(group["rootOffset"], 3), source=group_source,
                      count=group["framePointerCount"], end=group["structuralEndAddress"],
                      palette=palette_result)
        if index < 5:
            result["compressionSelector"] = source(0x37A2 + index, 1)
            result["compressionFlag"] = rom[0x37A2 + index]
        if index >= 5:
            result["inspectionFrames"] = group["frames"]
        groups.append(result)
        for frame in group["frames"]:
            at = group_source["romOffset"] + frame["index"] * 3
            pointers.extend(struct.pack("<I", at) + rom[at:at + 3])
            if index == 6:
                continue
            templates.extend(struct.pack("<BH", index, frame["index"]))
            templates.extend(frame["boundsBytes"])
            templates.append(frame["pieceCount"])
            for piece in frame["pieces"]:
                templates.extend((piece["x"], piece["y"], piece["paletteSelector"]))

    player_tables, players = [], []
    for level in range(9):
        at = 0xCFCF + level * 2
        address = sprites.word(rom, at)
        record = dict(menuLevel=level, pointer=source(at, 2), source=far(3, address, 270))
        player_tables.append(record)
        tables.append(table(f"playerPalettes_{level}", record["source"]["romOffset"], 18, 15))
        for character in range(15):
            raw = sprites.read(rom, 3, address + character * 18, 18)
            players.append(dict(menuLevel=level, characterIndex=character,
                                source=far(3, address + character * 18, 18),
                                packedHex=packed(raw).hex(),
                                initialPlayerGroupIndex=rom[0x8000 + character],
                                initialPlayerGroupSelectorSource=source(0x8000 + character, 1)))

    # Entry windows preserve exact provenance; their size is not a claim of a
    # complete routine boundary. The sparse decoder alone has a proved end.
    evidence_spec = [("nativeSparseDecoder", 0x1D3F, 0x27),
                     ("nativeAssemblerEntry", 0x1898, 32),
                     ("nativeFrameResolverEntry", 0x1D66, 32),
                     ("nativeArtConsumerEntry", 0x1B5C, 32),
                     ("nativePlayerPaletteLoaderEntry", 0x2AA2, 32),
                     ("nativeDisplaySpanCopyEntry", 0x166B, 32),
                     ("runtimeFrameTableEndCode", 0xB8C1, 16),
                     ("nativeInitialPlayerGroupConsumer", 0x80CD, 12),
                     ("balanceSharedUploadLoader", 0xB72E, 0x13),
                     ("balanceActorInitializer", 0xB6FA, 0x34),
                     ("balanceActorConstructor", 0xB754, 0x19),
                     ("balanceBackReferenceDecoder", 0x0E17, 0x8D)]
    evidence = [dict(role=role, source=source(at, size), rawHex=rom[at:at + size].hex())
                for role, at, size in evidence_spec]
    assert len(pointers) == 3393 * 7 and len(templates) == 3392 * 8 + 29781 * 3
    return dict(schemaVersion=1, romSha256=sprites.SHA,
                provenance="Original ROM plus independent source/native Python census; no production output",
                framePointers=3393, sourceFrames=3392, pieces=29781,
                pointerDigest=dict(schema="Group/index order: physical pointer offset u32le, then exact far-pointer bytes (3)",
                                   bytes=len(pointers), sha256=sprites.sha(pointers)),
                templateDigest=dict(schema="Group/index order, excluding runtime group6: group u8, frame u16le, raw bounds (4), piece count u8, each raw X/Y/palette triple",
                                    bytes=len(templates), sha256=sprites.sha(templates)),
                groups=groups, sourceTables=tables, evidence=evidence,
                playerPaletteTables=player_tables, playerPalettes=players)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    result = generate(rom)
    assert args.rom.read_bytes() == rom
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(output=str(args.output), outputBytes=args.output.stat().st_size,
                          sourceFrames=result["sourceFrames"], sourceTables=len(result["sourceTables"]),
                          pointerDigest=result["pointerDigest"], templateDigest=result["templateDigest"])))


if __name__ == "__main__":
    main()

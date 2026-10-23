"""Bounded source research for THPS2 GBC static maps and their image owners.

Preserves source records and distinguishes the separate scrolling tables. No
cartridge execution, no production catalog edits, and no original ZIP writes.
"""
from __future__ import annotations

import argparse
import copy
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct
import sys

sys.dont_write_bytecode = True
import thps12_graphics as graphics
from extract_bizhawk_state import read_fields
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA256 = graphics.PROFILES["thps2"]["sha256"]


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def source_offset(bank: int, address: int, size: int = 1) -> int:
    if not 0 < bank < 128 or not 0x4000 <= address or address + size > 0x8000:
        raise ValueError(f"Unbounded ROM source {bank:02X}:{address:04X}+{size:X}")
    return bank * 0x4000 + address - 0x4000


def static_maps(rom: bytes) -> dict:
    dimensions = [list(rom[i:i+4]) for i in range(0x22A9D, 0x22AB5, 4)]
    rows = []
    for index in range(45):
        at = 0x228D5 + index * 8
        raw = rom[at:at+8]
        map_address, block_address = struct.unpack_from("<H", raw, 1)[0], struct.unpack_from("<H", raw, 4)[0]
        row = dict(index=index, offset=at, raw=raw.hex(), unused_prefix=raw[0],
                   map_bank=raw[3], map_address=map_address, block_bank=raw[6],
                   block_address=block_address, dimension_index=raw[7])
        rows.append(row)
        if map_address == 0 and block_address == 0:
            row["status"] = "null-descriptor"
            continue
        height, width, y, x = dimensions[raw[7]]
        assert height > 0 and width > 0 and not (height | width) & 1
        cells = height * width // 4
        map_start = source_offset(raw[3], map_address, cells * 2)
        data = rom[map_start:map_start+cells*2]
        block_ids = [data[i] | data[cells+i] << 8 for i in range(cells)]
        blocks = source_offset(raw[6], block_address, (max(block_ids)+1) * 8)
        tile_ids, attrs = bytearray(width*height), bytearray(width*height)
        for i, block in enumerate(block_ids):
            by, bx = divmod(i, width//2)
            for corner in range(4):
                target = (by*2 + corner//2)*width + bx*2 + corner%2
                attrs[target], tile_ids[target] = rom[blocks+block*8+corner*2:blocks+block*8+corner*2+2]
        row.update(status="ROM-backed authored rectangle; tile-number addend zero before owner binding",
                   width_tiles=width, height_tiles=height, x_tiles=x, y_tiles=y,
                   map_source_offset=map_start, map_source_size=len(data), map_source_hex=data.hex(),
                   map_sha256=sha(data), block_source_offset=blocks,
                   metatile_indices=block_ids, referenced_metatile_prefix_size=(max(block_ids)+1)*8,
                   tile_indices_hex=tile_ids.hex(), attributes_hex=attrs.hex(),
                   tiles_sha256=sha(tile_ids), attributes_sha256=sha(attrs))
    return dict(table_offset=0x228D5, table_end=0x22A3D, records=rows,
                dimension_table_offset=0x22A9D, dimension_table_end=0x22AB5,
                dimensions_height_width_y_x=dimensions,
                extent_evidence="0AAF loads bank8:68D5; 0C60 multiplies selector by eight. Separate scrolling consumers 0BB7/0BBC load 6A3D/6A5D. Dimensions 0ACB loads 6A9D, bounded by independently selected 6AB5 at 0A28.")


def palettes(rom: bytes) -> dict:
    records = []
    for index in range(42):
        at = 0x10728 + index*2
        address = struct.unpack_from("<H", rom, at)[0]
        row = dict(index=index, offset=at, address=address)
        if 0x4000 <= address <= 0x7FC0:
            source = source_offset(4, address, 64)
            row.update(source_offset=source, source_hex=rom[source:source+64].hex(),
                       source_sha256=sha(rom[source:source+64]))
        else:
            row["status"] = "runtime-memory palette; no ROM colors inferred"
        records.append(row)
    return dict(table_offset=0x10728, table_end=0x1077C, records=records,
                extent_evidence="4728 u16 pointer array ends at its minimum ROM target477C; 46FE doubles the byte index and 470A copies exactly64bytes.",
                bg_wram_address=0xC0B6, obj_wram_address=0xC0F6)


def display_scripts(rom: bytes) -> list[dict]:
    # Each recorded root is tied to a literal LD DE,<script>; CALL/JP 190A.
    # The bounded executable banks/calls are retained for independent inspection.
    roots = {}
    for at in range(0x1C000-6):
        if rom[at] == 0x11 and rom[at+3:at+6] in (b"\xCD\x0A\x19", b"\xC3\x0A\x19"):
            address = struct.unpack_from("<H", rom, at+1)[0]
            bank = at//0x4000 if address >= 0x4000 else 0
            if (bank == 0 and address >= 0x4000) or address >= 0x8000:
                continue
            roots.setdefault((bank, address), []).append(dict(offset=at, raw=rom[at:at+6].hex(), role="literal-script-selection"))
    for start, count in ((0x1E44, 3), (0x1E4A, 4)):
        for index in range(count):
            address = struct.unpack_from("<H", rom, start+index*2)[0]
            roots.setdefault((0, address), []).append(dict(offset=start+index*2,
                raw=rom[start+index*2:start+index*2+2].hex(), role="native-script-array-1E28", selector=index))
    lengths = {0:0, 2:1, 4:2, 6:0, 8:2, 10:1, 12:0, 16:4, 18:5, 20:1,
               24:4, 26:1, 28:0, 30:5, 32:0, 34:0, 36:2, 38:2, 40:1, 42:4, 44:1}
    rows = []
    for (bank, address), evidence in sorted(roots.items()):
        at = graphics.gbc_disasm.rom_offset(bank, address)
        events, seen, return_to = [], set(), None
        for _ in range(1000):
            if at in seen:
                events.append(dict(offset=at, stop="repeated structural address")); break
            seen.add(at)
            origin, opcode = at, rom[at]
            at += 1
            size = rom[at]+1 if opcode == 14 else (9 if rom[at] == 2 else 1) if opcode == 22 else lengths.get(opcode)
            if size is None:
                events.append(dict(offset=origin, opcode=opcode, stop="unknown opcode")); break
            args = list(rom[at:at+size]); at += size
            event = dict(offset=origin, opcode=opcode, args=args, raw=rom[origin:at].hex())
            events.append(event)
            if opcode == 0:
                break
            if opcode in (4,8):
                target = args[0] | args[1] << 8
                if opcode == 4:
                    if return_to is not None:
                        event["stop"] = "nested retained script call"; break
                    return_to = at
                at = graphics.gbc_disasm.rom_offset(bank if target >= 0x4000 else 0, target)
            elif opcode == 6:
                if return_to is None:
                    event["stop"] = "external script return"; break
                at, return_to = return_to, None
            elif opcode in (36,38):
                event["native_function"] = args[0] | args[1] << 8
                event["state_effects"] = "unresolved; not assumed pure"
        rows.append(dict(bank=bank, address=address, evidence=evidence, events=events))
    return rows


def direct_owners(rom: bytes, game: dict) -> list[dict]:
    owners = []
    for script in game["display_scripts"]:
        transfers, transfer_commands, maps = [], [], []
        for event in script["events"]:
            opcode = event.get("opcode")
            if opcode in (36,38):
                # Inspected native wait callbacks only change C652/carry flags.
                target = event["native_function"]
                if target == 0x213B or (script["bank"] == 4 and target == 0x5C0D):
                    continue
                transfers, transfer_commands, maps = [], [], []
            elif opcode == 44:
                # Compressed source uploads need their own ordered ownership model.
                transfers, transfer_commands, maps = [], [], []
            elif opcode == 14:
                transfers.extend(event["args"][1:])
                transfer_commands.append(event["offset"])
            elif opcode == 16 and event["args"][3] != 1:
                maps.append(event)
            elif opcode == 18:
                palette_id = event["args"][3]
                if palette_id != 0xFF:
                    for m in maps:
                        if m["args"][0] != 0 and transfers:
                            owners.append(dict(mapIndex=m["args"][0], mapCommandOffset=m["offset"],
                                transferCommandOffset=transfer_commands[-1], transferCommandOffsets=list(transfer_commands),
                                paletteCommandOffset=event["offset"], transferIndices=list(transfers), bgPaletteIndex=palette_id,
                                tileNumberAddend=m["args"][2], destinationSelector=m["args"][1], mapMode=m["args"][3],
                                scriptBank=script["bank"], scriptAddress=script["address"]))
                maps = []
    return owners


def native_owners(rom: bytes) -> list[dict]:
    rows = []
    # 4:5C97..5CAF wraps C653 over0..7. Both consumers use that exact byte.
    for selector in range(8):
        at = 0x11EB0+selector*2
        transfers = list(rom[at:at+2])
        rows.append(dict(mapIndex=33+selector, mapCommandOffset=None,
            transferCommandOffset=None, paletteCommandOffset=0x11E7F,
            transferIndices=transfers, bgPaletteIndex=40, tileNumberAddend=0,
            attributeOverride=4, scriptBank=4, scriptAddress=0x5E68, selector=selector,
            selectorEvidence=[dict(offset=a, raw=rom[a:a+n].hex(), role=role) for a,n,role in
                [(0x11C97,0x1B,"selector-domain0..7"),(0x11E93,0x1D,"transfer-consumer"),
                 (at,2,"correlated-transfer-pair"),(0x11EC9,14,"map-selector-plus33"),
                 (0x11ED7,28,"authored-attribute-override04")]]))
    # The authored templates precede native text/widget writes. Preserve that
    # layer distinction instead of presenting the complete live interface.
    for map_id, script, map_at, transfer_ats, palette_at in [
        (18,0x6E1D,0x1AE4C,[0x1AE29,0x1AE2F],0x1AE3F),
        (19,0x6974,0x1A9E0,[0x1A980,0x1A986],0x1A99E)]:
        transfers = []
        for at in transfer_ats:
            assert rom[at] == 14
            transfers.extend(rom[at+2:at+2+rom[at+1]])
        assert rom[map_at:map_at+3] == bytes([1,0,map_id])
        rows.append(dict(mapIndex=map_id,mapCommandOffset=None,transferCommandOffset=transfer_ats[-1],
            transferCommandOffsets=transfer_ats,paletteCommandOffset=palette_at,
            transferIndices=transfers,bgPaletteIndex=rom[palette_at+4],tileNumberAddend=0,
            scriptBank=6,scriptAddress=script,mapMode=2,
            layer="authored template before source-driven text/widget overlays",
            selectorEvidence=[dict(offset=map_at,raw=rom[map_at:map_at+8].hex(),role="literal-native-map-submit")]))
    # The map7 script loads both uncompressed backing tiles and decoder0's
    # WRAM2 output via zero-source transfer20; decoder3/transfer23 supply OBJ
    # artwork in8000. Keep exact operations, including the unused OBJ transfer.
    for map_id, map_at in [(7,0x1853B),(8,0x18542)]:
        rows.append(dict(mapIndex=map_id,mapCommandOffset=map_at,transferCommandOffset=0x18553,
            paletteCommandOffset=0x1854D,transferIndices=[21,22,20,23],
            transferOperations=[dict(index=21),dict(index=22),dict(index=20,compressionIndex=0),
                                dict(index=23,compressionIndex=3)],
            bgPaletteIndex=10,tileNumberAddend=0,scriptBank=6,scriptAddress=0x4530,
            layer="authored rectangle before selected portrait and widget overlays",
            selectorEvidence=[dict(offset=0x1853B,raw=rom[0x1853B:0x18564].hex(),role="ordered-script-map-palette-raw-and-compressed-transfers")]))
    # 6:4BE2 initializes C666 with0..6 (count7);4AA4 copies a selected
    # entry to C5F6. 745D adds21 and submits mode2. Later744C/785D text and
    # progress widgets are outside this original authored map layer.
    for selector in range(7):
        rows.append(dict(mapIndex=21+selector,mapCommandOffset=None,
            transferCommandOffset=0x1B421,paletteCommandOffset=0x1B425,
            transferIndices=[74,75],bgPaletteIndex=27,tileNumberAddend=0,
            scriptBank=6,scriptAddress=0x7412,mapMode=2,selector=selector,
            layer="authored template before source-driven text/progress overlays",
            selectorEvidence=[dict(offset=a,raw=rom[a:a+n].hex(),role=role) for a,n,role in
                [(0x18BE2,13,"level-selector-values0..6"),(0x18A9E,14,"selected-level-id"),
                 (0x1B45D,17,"map-selector-plus21"),(0x1B421,18,"script-transfer-palette-map-order")]]))
    return rows


def render_screen(rom: bytes, game: dict, destination: Path, binding: dict) -> dict:
    """Use the reviewed signed-2bpp renderer with explicit source operations.

    This adapter gives the renderer an in-memory source buffer for native WRAM2
    decoder output. Synthetic offsets never enter source provenance metadata.
    """
    patched_rom = bytearray(rom)
    working = copy.deepcopy(game)
    transfers = working["transfer_table"]["records"]
    compression_evidence = []
    for operation in binding.get("transferOperations",[]):
        if "compressionIndex" not in operation:
            continue
        index = operation["compressionIndex"]
        at = 0x1F4B6+index*4
        raw = rom[at:at+4]
        size = raw[0]*16
        source = source_offset(raw[1],struct.unpack_from("<H",raw,2)[0])
        data, metadata = graphics.decode_lzss(rom,source,size)
        transfer = transfers[operation["index"]]
        assert transfer["source_address"] == 0 and transfer["count"]*16 <= len(data)
        compression_evidence.append(dict(selector=index,descriptor_offset=at,descriptor_hex=raw.hex(),
            source_offset=source,requested_bytes=size,decoded_bytes=len(data),decoded_sha256=sha(data),decode=metadata,
            upload_transfer_index=operation["index"],uploaded_bytes=transfer["count"]*16))
        transfer["physical_source"],transfer["source_range_in_rom"] = len(patched_rom),True
        patched_rom.extend(data)
    if "attributeOverride" in binding:
        m = working["metatile_maps"]["records"][binding["mapIndex"]]
        m["attributes_hex"] = bytes([binding["attributeOverride"]])*len(bytes.fromhex(m["attributes_hex"]))
        m["attributes_hex"] = m["attributes_hex"].hex()
    result = graphics.thps1_bound_screens(bytes(patched_rom),working,destination,[binding])[0]
    if compression_evidence:
        result["compressedSourceEvidence"] = compression_evidence
    return result


def capture_comparisons(rom: bytes, game: dict, directory: Path, images: Path) -> list[dict]:
    rows = []
    for path in sorted(directory.glob("frame_*_vram.bin")):
        vram = path.read_bytes()
        assert len(vram) == 0x4000
        name = path.name.removesuffix("_vram.bin")
        wram = path.with_name(name+"_wram.bin").read_bytes()
        row = dict(capture=name, map_matches=[], captured_map_selector=wram[0x177],
                   captured_map_mode=wram[0x176], captured_tile_addend=wram[0x181],
                   captured_bg_palette_selector=wram[0xB4], captured_obj_palette_selector=wram[0xB5])
        for source in game["metatile_maps"]["records"]:
            if "tile_indices_hex" not in source:
                continue
            tiles, attrs = bytes.fromhex(source["tile_indices_hex"]), bytes.fromhex(source["attributes_hex"])
            for target in (0x1800,0x1C00):
                positions = [target+(source["y_tiles"]+y)*32+source["x_tiles"]+x
                             for y in range(source["height_tiles"]) for x in range(source["width_tiles"])]
                actual_tiles = bytes(vram[i] for i in positions)
                actual_attrs = bytes(vram[i+0x2000] for i in positions)
                addend = (actual_tiles[0]-tiles[0]) & 255
                if actual_attrs == attrs and all((t+addend)&255 == a for t,a in zip(tiles,actual_tiles)):
                    row["map_matches"].append(dict(map_index=source["index"], map_address=target+0x8000,
                        tile_number_addend=addend, matched_tile_and_attribute_bytes=len(tiles)*2))
        for label, offset in (("bg",0xB6),("obj",0xF6)):
            raw = wram[offset:offset+64]
            row[label+"_wram_palette_hex"] = raw.hex()
            row[label+"_palette_matches"] = [p["index"] for p in game["palette_table"]["records"] if p.get("source_hex") == raw.hex()]
        state_path = path.with_name(name+".State")
        if state_path.exists():
            _, fields = read_fields(state_path)
            row["native_palette_arrays"] = {name: data.hex() for name,data in fields.items()
                if name.endswith(("/bgpData_", "/objpData_")) and len(data)==64}
            for label, suffix in (("bg","/bgpData_"),("obj","/objpData_")):
                native = next(value for key,value in fields.items() if key.endswith(suffix))
                row[label+"_native_palette_matches"] = [p["index"] for p in game["palette_table"]["records"]
                    if p.get("source_hex") == native.hex()]
                row[label+"_native_vs_wram_equal"] = native.hex() == row[label+"_wram_palette_hex"]
        for match in row["map_matches"]:
            screen = next((s for s in game["bound_screens"] if s["mapIndex"] == match["map_index"]),None)
            if screen is None:
                continue
            match["tile_transfer_comparisons"] = []
            for index in screen["usedTransferIndices"]:
                transfer = game["transfer_table"]["records"][index]
                target = transfer["destination_address"]-0x8000+(0x2000 if transfer["bank_and_flag"]&128 else 0)
                size, start = transfer["count"]*16, transfer["physical_source"]
                match["tile_transfer_comparisons"].append(dict(index=index, bytes=size,
                    full_range_matches=vram[target:target+size] == rom[start:start+size]))
            native_png = path.with_name(name+".png")
            authored_png = images/f"screen-{match['map_index']:02d}.png"
            if native_png.exists() and authored_png.exists():
                native_image = graphics.Image.open(native_png).convert("RGBA")
                authored_image = graphics.Image.open(authored_png).convert("RGBA")
                if native_image.size == authored_image.size:
                    a,b = native_image.tobytes(),authored_image.tobytes()
                    match["framebuffer_comparison"] = dict(native_rgba_sha256=sha(a),authored_rgba_sha256=sha(b),
                        different_rgba_channels=sum(x!=y for x,y in zip(a,b)))
                    native_palette = next((value for key,value in row.get("native_palette_arrays",{}).items()
                                           if key.endswith("/bgpData_")),None)
                    if native_palette is not None:
                        palette_game = copy.deepcopy(game)
                        palette_game["palette_table"]["records"][screen["bgPaletteIndex"]]["source_hex"] = native_palette
                        diagnostic = graphics.thps1_bound_screens(rom,palette_game,images,[screen],write_png=False)[0]
                        match["framebuffer_comparison"]["source_tiles_with_captured_palette_rgba_sha256"] = diagnostic["rgbaSha256"]
                        match["framebuffer_comparison"]["source_tiles_with_captured_palette_equal_native"] = diagnostic["rgbaSha256"] == sha(a)
        rows.append(row)
    return rows


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT/"TestOutput/gbc-thps2-screens")
    parser.add_argument("--captures", type=Path, default=ROOT/"TestOutput/gbc-bizhawk/thps2-boot-01")
    args = parser.parse_args()
    path = gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    rom = path.read_bytes()
    assert sha(rom) == SHA256
    args.output.mkdir(parents=True, exist_ok=True)
    game = dict(rom_sha256=SHA256, metatile_maps=static_maps(rom), palette_table=palettes(rom),
                transfer_table=dict(records=[graphics.descriptor(rom,0x1F1EC,i) for i in range(119)]))
    game["scrolling_tables"] = [dict(table_offset=a, table_end=b, count=(b-a)//8,
        raw=rom[a:b].hex(), status="separate scrolling-map table, not static-image records")
        for a,b in ((0x22A3D,0x22A5D),(0x22A5D,0x22A85))]
    game["display_scripts"] = display_scripts(rom)
    game["direct_owner_candidates"] = direct_owners(rom,game)
    game["native_owner_candidates"] = native_owners(rom)
    game["bound_screens"], game["unresolved_direct_owners"] = [], []
    for binding in game["direct_owner_candidates"]+game["native_owner_candidates"]:
        try:
            game["bound_screens"].append(render_screen(rom,game,args.output/"screens",binding))
        except (AssertionError, KeyError) as error:
            game["unresolved_direct_owners"].append(dict(binding, error=type(error).__name__))
    game["capture_comparisons"] = capture_comparisons(rom,game,args.captures,args.output/"screens")
    owned = sorted({screen["mapIndex"] for screen in game["bound_screens"]})
    game["coverage"] = dict(staticMapDescriptors=45,romBackedMaps=44,nullMapIndices=[0],
        sourceBoundBackgrounds=len(owned),sourceBoundMapIndices=owned,
        unresolvedRomMapIndices=sorted(set(range(1,45))-set(owned)),
        scrollingTableRecordCounts=[4,5],paletteSelectors=42,romPaletteSources=41,runtimePaletteIndices=[2])
    game["source_excerpts"] = graphics.common.write_excerpts(rom,args.output,[
        ("thps2-static-map-submission-and-loader",0xA12,0xBAB),
        ("thps2-scrolling-selector-and-map-index",0xBAB,0xC6E),
        ("thps2-display-script-interpreter",0x175C,0x196E),
        ("thps2-palette-copy",0x106FA,0x10728),
        ("thps2-map33-selector-domain",0x11C8E,0x11CBD),
        ("thps2-map33-transfer-map-attribute-selectors",0x11E8A,0x11EF3),
        ("thps2-map18-selector-and-overlay",0x1AE4C,0x1AED6),
        ("thps2-map19-selector-and-overlay",0x1A9E0,0x1AA28),
        ("thps2-level-id-selection",0x18A9E,0x18ABC),
        ("thps2-level-selector-initialization",0x18BD7,0x18C38),
        ("thps2-map21-selector-and-overlay",0x1B45D,0x1B48D),
        ("thps2-high-color-entry",0x356A,0x3579),
        ("thps2-high-color-palette-streaming",0x3579,0x35F7)])
    (args.output/"screens.json").write_text(json.dumps(game,indent=2)+"\n")
    print(json.dumps(dict(coverage=game["coverage"],scripts=len(game["display_scripts"]),
        unresolved_owners=game["unresolved_direct_owners"],
        captures=[dict(capture=row["capture"],maps=[match["map_index"] for match in row["map_matches"]],
            framebuffer=[match.get("framebuffer_comparison") for match in row["map_matches"]])
            for row in game["capture_comparisons"]]),indent=2))


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Source-derived THPS1/THPS2 transfer-table research; no original code execution."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import sys

from PIL import Image, ImageDraw

import compare_thps12 as common

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tools/reverse-engineering/gbc"))
import gbc_disasm

PROFILES = {
    "thps1": {"sha256": "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c",
              "table": 0x1C01C, "table_end": 0x1C352, "submit": 0x091E, "consumer": 0x0ACA, "dma": 0x096D},
    "thps2": {"sha256": "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3",
              "table": 0x1F1EC, "table_end": 0x1F4B6, "submit": 0x080C, "consumer": 0x09E9, "dma": 0x085B},
}


def decode_lzss(rom: bytes, start: int, expected_size: int) -> tuple[bytes, dict]:
    """Literal 3408-path token rules, including native final-token overshoot."""
    ring = bytearray(2048)
    cursor = 0x7EE
    position = start + 2
    bank_end = (start // 0x4000 + 1) * 0x4000
    output = bytearray()
    tokens = []
    flags, left = 0, 0

    def read() -> int:
        nonlocal position
        if position >= min(bank_end, len(rom)):
            raise ValueError("Compressed stream exceeds its selected CPU ROM window")
        value = rom[position]
        position += 1
        return value

    while len(output) < expected_size:
        if not left:
            flags, left = read(), 8
        origin = position
        if flags & 1:
            values = [read()]
            source = None
        else:
            low, high = read(), read()
            source = ((high & 0xF0) << 4 | low) & 0x7FF
            values = []
            # This path must copy progressively; overlapping history is legal.
            for i in range((high & 15) + 3):
                value = ring[(source + i) & 0x7FF]
                values.append(value)
                ring[cursor] = value
                cursor = (cursor + 1) & 0x7FF
        if source is None:
            ring[cursor] = values[0]
            cursor = (cursor + 1) & 0x7FF
        tokens.append({"input_offset": origin, "output_offset": len(output), "size": len(values),
                       "history_source": source})
        output.extend(values)
        flags >>= 1
        left -= 1
    return bytes(output), {"offset": start, "stored_header_u16": int.from_bytes(rom[start:start + 2], "little"),
                           "consumed_size": position - start, "requested_size": expected_size,
                           "decoded_size": len(output), "final_token_overshoot": len(output) - expected_size,
                           "source_sha256": hashlib.sha256(rom[start:position]).hexdigest(),
                           "decoded_sha256": hashlib.sha256(output).hexdigest(),
                           "token_count": len(tokens), "tokens": tokens}


def decode_cpu_reference(rom: bytes, start: int, expected_size: int) -> tuple[bytes, int, list[dict]]:
    """Independent native BC-sentinel/work-counter transcription of 3408..3501."""
    memory = bytearray(2048)
    ring_write = 0x7EE
    data = bytearray()
    hl = start + 2
    bc = 0
    calls = []
    while len(data) < expected_size:
        byte_work = 0
        while byte_work < 0xF0 and len(data) < expected_size:
            bc >>= 1
            if not bc & 0x100:
                bc = 0xFF00 | rom[hl]
                hl += 1
            if bc & 1:
                value = rom[hl]
                hl += 1
                data.append(value)
                memory[ring_write] = value
                ring_write = (ring_write + 1) & 0x7FF
                byte_work = (byte_work + 1) & 255
            else:
                d, e = rom[hl:hl + 2]
                hl += 2
                limit = (e & 15) + 2
                source_bc = ((e >> 4) << 8) | d
                a = 0
                while True:
                    source_de = (source_bc + a) & 0x7FF
                    value = memory[source_de]
                    memory[ring_write] = value
                    ring_write = (ring_write + 1) & 0x7FF
                    byte_work = (byte_work + 1) & 255
                    data.append(value)
                    if a == limit:
                        break
                    a += 1
            if hl > (start // 0x4000 + 1) * 0x4000:
                raise ValueError("Native reference crossed the selected ROM window")
        calls.append({"input_offset": hl, "output_bytes": len(data), "ring_cursor": ring_write,
                      "bc": bc, "work_counter": byte_work})
    return bytes(data), hl - start, calls


def compressed_candidates(rom: bytes) -> list[dict]:
    result = []
    for index in range(256):
        offset = 0x1F4B6 + index * 4
        raw = rom[offset:offset + 4]
        size, bank = raw[:2]
        address = int.from_bytes(raw[2:], "little")
        if not size or bank >= len(rom) // 0x4000 or not 0x4000 <= address < 0x8000:
            break
        start = bank * 0x4000 + address - 0x4000
        entry = {"index": index, "offset": offset, "raw": raw.hex(), "size": size * 16,
                 "bank": bank, "address": address, "source_offset": start}
        try:
            output, entry["decode"] = decode_lzss(rom, start, size * 16)
            reference, consumed, states = decode_cpu_reference(rom, start, size * 16)
            if output != reference or consumed != entry["decode"]["consumed_size"]:
                raise AssertionError("Portable and native-control reference disagree")
            entry["decode"]["native_work_calls"] = states
            entry["decode"]["native_reference_matches"] = True
        except ValueError as error:
            entry["error"] = str(error)
        result.append(entry)
    return result


def tile_atlas(data: bytes) -> Image.Image:
    tile_count = len(data) // 16
    pixels = bytearray(128 * max(8, ((tile_count + 15) // 16) * 8))
    for tile in range(tile_count):
        for y in range(8):
            low, high = data[tile * 16 + y * 2:tile * 16 + y * 2 + 2]
            for x in range(8):
                value = ((low >> (7 - x)) & 1) | (((high >> (7 - x)) & 1) << 1)
                pixels[((tile // 16) * 8 + y) * 128 + (tile % 16) * 8 + x] = 255 - value * 85
    return Image.frombytes("L", (128, len(pixels) // 128), bytes(pixels))


def write_images(rom: bytes, report: dict, destination: Path) -> None:
    destination.mkdir(parents=True, exist_ok=True)
    count = (report["profile"]["table_end"] - report["profile"]["table"]) // 6
    records = report["byte_index_domain_descriptors"][:count]
    report["transfer_table"] = {"count": count, "source_sha256": hashlib.sha256(
        rom[report["profile"]["table"]:report["profile"]["table_end"]]).hexdigest(),
        "records": records}
    image_rows = []
    for row in records:
        if not row["source_range_in_rom"] or row["destination_address"] >= 0x9800:
            continue
        start = row["physical_source"]
        contents = rom[start:start + row["count"] * 16]
        name = f"transfer-{row['index']:03d}-tiles.png"
        tile_atlas(contents).save(destination / name)
        row["diagnostic_tile_atlas"] = name
        row["source_sha256"] = hashlib.sha256(contents).hexdigest()
        image_rows.append((name, row["index"]))
    compressed = report.get("compressed_table_candidates", [])
    contact = Image.new("L", (4 * 136, ((len(compressed) + 3) // 4) * 160), 210) if compressed else None
    if contact:
        draw = ImageDraw.Draw(contact)
        for record in compressed:
            if "decode" not in record:
                continue
            contents, _ = decode_lzss(rom, record["source_offset"], record["size"])
            name = f"compressed-{record['index']:02d}-tiles.png"
            image = tile_atlas(contents[:record["size"]])
            image.save(destination / name)
            record["diagnostic_tile_atlas"] = name
            x, y = record["index"] % 4 * 136, record["index"] // 4 * 160
            contact.paste(image, (x, y + 20))
            draw.text((x, y), str(record["index"]), fill=0)
        contact.save(destination / "compressed-contact.png")
    report["diagnostic_policy"] = "Raw native 2bpp pixels; fixed white-to-black diagnostic palette; 16 tiles per row; no authored assembly or palette binding implied."
    for row in report.get("metatile_maps", {}).get("records", []):
        if "tile_indices_hex" in row:
            prefix = f"map-{row['index']:02d}"
            (destination / f"{prefix}.tiles.bin").write_bytes(bytes.fromhex(row["tile_indices_hex"]))
            (destination / f"{prefix}.attributes.bin").write_bytes(bytes.fromhex(row["attributes_hex"]))
    for row in report.get("palette_table", {}).get("records", []):
        if "source_hex" in row:
            (destination / f"palette-{row['index']:02d}.bin").write_bytes(bytes.fromhex(row["source_hex"]))


def compare_thps1_captures(report: dict, rom: bytes, directory: Path, images: Path) -> list[dict]:
    comparisons = []
    for path in sorted(directory.glob("frame_*_vram.bin")):
        data = path.read_bytes()
        if len(data) != 16384:
            raise ValueError("Expected both native VRAM banks")
        prefix = path.name.removesuffix("_vram.bin")
        row = {"capture": prefix, "vram_sha256": hashlib.sha256(data).hexdigest(), "map_matches": []}
        for source in report["metatile_maps"]["records"]:
            if "tile_indices_hex" not in source:
                continue
            width, height = source["width_tiles"], source["height_tiles"]
            x, y = source["x_tiles"], source["y_tiles"]
            tile_ids, attrs = bytes.fromhex(source["tile_indices_hex"]), bytes.fromhex(source["attributes_hex"])
            for address in (0x1800, 0x1C00):
                indices = [address + (y + ry) * 32 + x + rx for ry in range(height) for rx in range(width)]
                captured_tiles = bytes(data[i] for i in indices)
                captured_attrs = bytes(data[i + 0x2000] for i in indices)
                shift = (captured_tiles[0] - tile_ids[0]) & 255
                if captured_attrs == attrs and all((a + shift) & 255 == b for a, b in zip(tile_ids, captured_tiles)):
                    row["map_matches"].append({"map_index": source["index"], "map_address": 0x8000 + address,
                                               "tile_number_addend": shift, "matched_tile_and_attribute_bytes": len(tile_ids) * 2})
        wram_path = path.with_name(prefix + "_wram.bin")
        if wram_path.exists():
            wram = wram_path.read_bytes()
            for name, offset in (("bg", 0x118), ("obj", 0x158)):
                native = wram[offset:offset + 64]
                row[name + "_palette_matches"] = [p["index"] for p in report["palette_table"]["records"]
                                                     if p.get("source_hex") == native.hex()]
        for match in row["map_matches"]:
            screen = next((screen for screen in report["bound_screens"] if screen["mapIndex"] == match["map_index"]), None)
            if screen is None:
                continue
            matched_transfers = []
            for index in screen["usedTransferIndices"]:
                transfer = report["transfer_table"]["records"][index]
                target = transfer["destination_address"] - 0x8000 + (8192 if transfer["bank_and_flag"] & 128 else 0)
                start, size = transfer["physical_source"], transfer["count"] * 16
                matched_transfers.append({"index": index, "bytes": size,
                                          "complete_native_vram_range_matches_rom": data[target:target + size] == rom[start:start + size]})
            match["source_tile_transfers"] = matched_transfers
            png = path.with_name(prefix + ".png")
            if png.exists():
                original = Image.open(png).convert("RGBA")
                authored = Image.open(images / f"screen-{match['map_index']:02d}.png").convert("RGBA")
                if original.size == authored.size:
                    left, right = original.tobytes(), authored.tobytes()
                    match["framebuffer_comparison"] = {
                        "authored_rgba_sha256": hashlib.sha256(right).hexdigest(),
                        "native_rgba_sha256": hashlib.sha256(left).hexdigest(),
                        "different_rgba_channels": sum(a != b for a, b in zip(left, right)),
                        "policy": "Authored background vs live framebuffer, including live fades and sprite/text overlays in native image."}
        comparisons.append(row)
    return comparisons


def descriptor(rom: bytes, base: int, index: int) -> dict:
    start = base + index * 6
    raw = rom[start:start + 6]
    count, flags = raw[:2]
    source = int.from_bytes(raw[2:4], "little")
    destination = int.from_bytes(raw[4:], "little")
    bank = flags & 127
    physical_source = bank * 0x4000 + source - 0x4000 if bank and 0x4000 <= source < 0x8000 else None
    return {"index": index, "offset": start, "raw": raw.hex(), "count": count,
            "bank_and_flag": flags, "source_bank": bank, "source_address": source,
            "destination_address": destination, "physical_source": physical_source,
            "source_range_in_rom": physical_source is not None and source + count * 16 <= 0x8000 and physical_source + count * 16 <= len(rom),
            "destination_in_vram": 0x8000 <= destination < 0xA000,
            "destination_aligned": destination % 16 == 0,
            "source_aligned": source % 16 == 0}


def inspect(rom: bytes, profile: dict) -> dict:
    rows = [descriptor(rom, profile["table"], i) for i in range(256)]
    report = {"sha256": hashlib.sha256(rom).hexdigest(), "profile": profile,
              "byte_index_domain_descriptors": rows}
    if profile == PROFILES["thps2"]:
        report["compressed_table_candidates"] = compressed_candidates(rom)
    else:
        report["metatile_maps"] = thps1_metatile_maps(rom)
        report["palette_table"] = thps1_palettes(rom)
    return report


def thps1_palettes(rom: bytes) -> dict:
    rows = []
    for index in range((0x4841 - 0x47B5) // 2):
        offset = 0x107B5 + index * 2
        address = int.from_bytes(rom[offset:offset + 2], "little")
        row = {"index": index, "offset": offset, "address": address}
        if 0x4000 <= address <= 0x7FC0:
            start = 0x10000 + address - 0x4000
            raw = rom[start:start + 64]
            row.update(source_offset=start, source_hex=raw.hex(), source_sha256=hashlib.sha256(raw).hexdigest(),
                       rgb555=[int.from_bytes(raw[i:i + 2], "little") for i in range(0, 64, 2)])
        else:
            row["status"] = "Runtime-memory palette source; no ROM colors inferred."
        rows.append(row)
    return {"table_offset": 0x107B5, "table_end": 0x10841, "consumer": 0x10710, "records": rows,
            "extent_evidence": "70 u16 entries end at their minimum ROM target4841; consumer4710 uses a 2-byte index."}


def thps1_metatile_maps(rom: bytes) -> dict:
    dimensions = [list(rom[0x1C591 + i * 4:0x1C595 + i * 4]) for i in range(4)]
    rows = []
    for index in range((0x4522 - 0x4352) // 8):
        offset = 0x1C352 + index * 8
        raw = rom[offset:offset + 8]
        fill, map_bank, block_bank, shape = raw[0], raw[3], raw[6], raw[7]
        map_address = int.from_bytes(raw[1:3], "little")
        block_address = int.from_bytes(raw[4:6], "little")
        row = {"index": index, "offset": offset, "raw": raw.hex(), "fill_tile": fill,
               "map_bank": map_bank, "map_address": map_address, "block_bank": block_bank,
               "block_address": block_address, "dimension_index": shape}
        rows.append(row)
        if shape >= len(dimensions) or not (0x4000 <= map_address < 0x8000 and 0x4000 <= block_address < 0x8000):
            row["status"] = "No bounded ROM source in this descriptor."
            continue
        height, width, y, x = dimensions[shape]
        total = width * height // 4
        map_start = map_bank * 0x4000 + map_address - 0x4000
        block_start = block_bank * 0x4000 + block_address - 0x4000
        map_bytes = rom[map_start:map_start + total * 2]
        block_ids = [map_bytes[i] | map_bytes[total + i] << 8 for i in range(total)]
        tiles, attributes = bytearray(width * height), bytearray(width * height)
        for i, block in enumerate(block_ids):
            begin = block_start + block * 8
            if begin < 0 or begin + 8 > len(rom):
                raise ValueError("THPS1 metatile reference exceeds ROM")
            source = rom[begin:begin + 8]
            by, bx = divmod(i, width // 2)
            for corner in range(4):
                target = (by * 2 + corner // 2) * width + bx * 2 + corner % 2
                attributes[target], tiles[target] = source[corner * 2:corner * 2 + 2]
        row.update(status="Authored rectangle expanded with explicit tile-number offset0; graphics/palette selection not yet bound.",
                   width_tiles=width, height_tiles=height, y_tiles=y, x_tiles=x,
                   map_source_offset=map_start, map_source_size=len(map_bytes),
                   map_sha256=hashlib.sha256(map_bytes).hexdigest(), block_source_offset=block_start,
                   metatile_indices=block_ids, tile_indices_hex=tiles.hex(), attributes_hex=attributes.hex(),
                   tiles_sha256=hashlib.sha256(tiles).hexdigest(), attributes_sha256=hashlib.sha256(attributes).hexdigest())
    return {"table_offset": 0x1C352, "table_end": 0x1C522, "dimension_table_offset": 0x1C591,
            "dimensions_height_width_y_x": dimensions, "records": rows,
            "extent_evidence": "Source0BA0 base4352 and0D53 index*8; distinct scrolling-map table4522 loaded by0CAF. 58 entries:53 ROM-backed,5 null; earlier 67 count incorrectly included 9 scrolling descriptors."}


THPS1_BINDINGS = [
    # map ID, map-command offset, transfer-list offset, palette-command offset
    (3, 0x1ADD1, 0x1ADCB, 0x1ADD9), (5, 0x18D33, 0x18D2D, 0x18D38),
    (21, 0x250F, 0x250C, 0x2514), (22, 0x2607, 0x2604, 0x260C),
    (29, 0x27A6, 0x27A2, 0x27AB), (33, 0x18DDC, 0x18DD7, 0x18DE1),
    (34, 0x193E1, 0x193DC, 0x193E6), (46, 0x1A2B3, 0x1A2AF, 0x1A2B8),
    (47, 0x1A72C, 0x1A728, 0x1A735), (50, 0x1AE10, 0x1AE07, 0x1AE15),
    (51, 0x1AE26, 0x1AE07, 0x1AE2B), (52, 0x1AE3C, 0x1AE07, 0x1AE41),
    (53, 0x19660, 0x1965B, 0x19665), (56, 0x27BF, 0x27BC, 0x27C4),
    (57, 0x27D8, 0x27D5, 0x27DD),
]


def thps1_bound_screens(rom: bytes, game: dict, destination: Path, bindings: list[dict] | None = None, *, write_png: bool = True) -> list[dict]:
    """Original authored background layers; no live fades, OAM, text overlays."""
    results = []
    destination.mkdir(parents=True, exist_ok=True)
    if bindings is None:
        bindings = []
        for map_id, map_command, transfer_command, palette_command in THPS1_BINDINGS:
            assert rom[map_command:map_command + 2] == bytes([16, map_id])
            assert rom[transfer_command] == 14 and rom[palette_command] == 18
            bindings.append({"mapIndex": map_id, "mapCommandOffset": map_command,
                             "transferCommandOffset": transfer_command, "paletteCommandOffset": palette_command,
                             "transferIndices": list(rom[transfer_command + 2:transfer_command + 2 + rom[transfer_command + 1]]),
                             "bgPaletteIndex": rom[palette_command + 4], "tileNumberAddend": rom[map_command + 3]})
    for binding in bindings:
        map_id = binding["mapIndex"]
        m = game["metatile_maps"]["records"][map_id]
        ids, palette_id = binding["transferIndices"], binding["bgPaletteIndex"]
        pal = bytes.fromhex(game["palette_table"]["records"][palette_id]["source_hex"])
        vram, owners = bytearray(16384), [-1] * 16384
        for index in ids:
            transfer = game["transfer_table"]["records"][index]
            assert transfer["source_range_in_rom"] and transfer["destination_address"] < 0x9800
            start, size = transfer["physical_source"], transfer["count"] * 16
            target = transfer["destination_address"] - 0x8000 + (8192 if transfer["bank_and_flag"] & 128 else 0)
            vram[target:target + size] = rom[start:start + size]
            owners[target:target + size] = [index] * size
        width, height = m["width_tiles"] * 8, m["height_tiles"] * 8
        pixels, used = bytearray(width * height * 4), set()
        referenced_content = bytearray(pal)
        for cell, (tile, attr) in enumerate(zip(bytes.fromhex(m["tile_indices_hex"]), bytes.fromhex(m["attributes_hex"]))):
            tile = (tile + binding["tileNumberAddend"]) & 255
            target = (8192 if attr & 8 else 0) + 4096 + (tile if tile < 128 else tile - 256) * 16
            assert owners[target] >= 0 and len(set(owners[target:target + 16])) == 1
            used.add(owners[target])
            referenced_content.extend(vram[target:target + 16])
            for y in range(8):
                source_y = 7 - y if attr & 64 else y
                low, high = vram[target + source_y * 2:target + source_y * 2 + 2]
                for x in range(8):
                    shift = x if attr & 32 else 7 - x
                    value = ((low >> shift) & 1) | (((high >> shift) & 1) << 1)
                    rgb555 = int.from_bytes(pal[(attr & 7) * 8 + value * 2:(attr & 7) * 8 + value * 2 + 2], "little")
                    target_pixel = (((cell // m["width_tiles"]) * 8 + y) * width + (cell % m["width_tiles"]) * 8 + x) * 4
                    pixels[target_pixel:target_pixel + 4] = bytes([((rgb555 >> shift & 31) * 255 + 15) // 31 for shift in (0, 5, 10)] + [255])
        if write_png:
            Image.frombytes("RGBA", (width, height), bytes(pixels)).save(destination / f"screen-{map_id:02d}.png")
        results.append(dict(binding, usedTransferIndices=sorted(used), width=width, height=height,
                            rgbaSha256=hashlib.sha256(pixels).hexdigest(),
                            referencedContentSha256=hashlib.sha256(referenced_content).hexdigest()))
    return results


def thps1_native_owners(rom: bytes, game: dict) -> list[dict]:
    """Source-derived selectors supplement literal script map commands."""
    candidates = []
    # Native routines explicitly LD BC,<mapID00>; LD D,0; CALL 0AF1.
    native = {0x514D: [24], 0x57A0: [40], 0x5EEE: [39], 0x5FEB: [48],
              0x6331: [49], 0x663E: [41], 0x6643: [42], 0x69D0: [43],
              0x69D5: [44], 0x6C2E: [47], 0x7934: [27, 28]}
    for script in game["display_scripts"]:
        transfers, pending, transfer_command = [], [], None
        for event in script["events"]:
            opcode, args = event.get("opcode"), event.get("args", [])
            if opcode == 14:
                transfers, transfer_command = args[1:], event["offset"]
            elif opcode == 16:
                pending = [(args[0], args[2], {"kind": "scriptMap", "offset": event["offset"],
                                             "raw": rom[event["offset"]:event["offset"] + 5].hex()})]
            elif opcode in (36, 38) and event["native_function"] in native:
                function = event["native_function"]
                origin = gbc_disasm.rom_offset(script["bank"], function)
                if function == 0x7934:
                    assert rom[origin:origin + 6] == bytes.fromhex("fa0bc3c61b47")
                    proof = {"kind": "nativeMapFromBoolean", "functionOffset": origin,
                             "scriptCallOffset": event["offset"], "selectorAddress": 0xC30B,
                             "selectorDomain": [0, 1], "mapAddend": 27}
                else:
                    assert rom[origin:origin + 3] == bytes([1, 0, native[function][0]])
                    proof = {"kind": "nativeLiteralMap", "functionOffset": origin,
                             "scriptCallOffset": event["offset"], "mapValueOffset": origin + 2}
                pending = [(index, 0, proof) for index in native[function]]
            elif opcode == 18 and pending:
                for map_id, addend, proof in pending:
                    candidates.append({"mapIndex": map_id, "mapSelection": proof,
                                       "transferCommandOffset": transfer_command,
                                       "paletteCommandOffset": event["offset"],
                                       "transferIndices": list(transfers), "bgPaletteIndex": args[3],
                                       "tileNumberAddend": addend, "scriptRootOffset": script["offset"]})
                pending = []
    # All three native consumers select the same outer C337 and inner C41F.
    # 11 pointer entries end at the minimum target; every pointed array has five
    # inner records. Consumer 43AB maps inputs 5->0,6->3, leaving domain0..4.
    for outer in range(11):
        fields = [base + outer * 2 for base in (0x145A5, 0x1460B, 0x14635)]
        pointers = [gbc_disasm.rom_offset(5, int.from_bytes(rom[field:field + 2], "little")) for field in fields]
        for inner in range(5):
            transfer_start, map_start, palette_start = pointers[0] + inner * 4, pointers[1] + inner, pointers[2] + inner * 2
            candidates.append({"mapIndex": rom[map_start], "transferIndices": [x for x in rom[transfer_start:transfer_start + 4] if x],
                               "bgPaletteIndex": rom[palette_start], "tileNumberAddend": 0,
                               "mapSelection": {"kind": "correlatedNativeTables", "outerSelector": outer, "innerSelector": inner,
                                                "selectorAddresses": [0xC337, 0xC41F], "pointerOffsets": fields,
                                                "mapValueOffset": map_start, "transferIndicesOffset": transfer_start,
                                                "paletteIndexOffset": palette_start,
                                                "transferConsumer": 0x14478, "mapAndPaletteConsumer": 0x144B3}})
    unique = {}
    for candidate in candidates:
        key = candidate["mapIndex"]
        if key in unique:
            prior = unique[key]
            # Different explicit scripts may include different sprite transfers;
            # the background's palette must nevertheless agree in this census.
            assert prior["bgPaletteIndex"] == candidate["bgPaletteIndex"]
            prior["otherSelectorEvidence"].append(candidate)
        else:
            unique[key] = dict(candidate, otherSelectorEvidence=[])
    return [unique[index] for index in sorted(unique)]


def thps1_scripts(rom: bytes, game: dict) -> list[dict]:
    """Typed script survey. Native calls are recorded, never executed or assumed pure."""
    # Each root is an immediate LD DE followed by the proven CALL 1D35, including
    # both immediate arms where the native caller selects one of two scripts.
    roots = [(0, 0x212C), (0, 0x20CB), (0, 0x2508), (0, 0x2796), (0, 0x25FA),
             (5, 0x4401), (5, 0x6EBF), (5, 0x7903), (5, 0x6EF2),
             (6, 0x4D21), (6, 0x4DC6), (6, 0x5106), (6, 0x53CD), (6, 0x5542),
             (6, 0x564C), (6, 0x5767), (6, 0x5EC2), (6, 0x5FC2), (6, 0x62A3),
             (6, 0x630E), (6, 0x65F2), (6, 0x661B), (6, 0x671E), (6, 0x6938),
             (6, 0x6961), (6, 0x6C08), (6, 0x6DBF), (6, 0x6DEE), (6, 0x6DE4), (6, 0x6DF6),
             (6, 0x698A), (6, 0x69AD), (6, 0x65C9)]
    # 6:532B selects five scripts via 544C; its selector wraps at four.
    # 6:5620 selects three scripts via 56AC; its selector wraps at two.
    roots.extend((6, int.from_bytes(rom[base + i * 2:base + i * 2 + 2], "little"))
                 for base, count in ((0x1944C, 5), (0x196AC, 3), (0x18E04, 4)) for i in range(count))
    lengths = {0: 0, 2: 1, 4: 2, 6: 0, 8: 2, 10: 1, 12: 0,
               16: 4, 18: 5, 20: 1, 24: 4, 26: 1, 28: 0, 30: 3,
               32: 0, 34: 0, 36: 2, 38: 2, 40: 1, 42: 1, 44: 4}
    result = []
    for bank, address in roots:
        start = gbc_disasm.rom_offset(bank, address)
        position, return_to, loop = start, None, None
        events, visits = [], set()
        for step in range(1000):
            if position in visits:
                events.append({"offset": position, "stop": "repeated control-flow address"})
                break
            visits.add(position)
            origin, opcode = position, rom[position]
            position += 1
            size = lengths.get(opcode)
            if opcode == 14:
                size = rom[position] + 1
            elif opcode == 22:
                size = 9 if rom[position] == 2 else 1
            if size is None:
                events.append({"offset": origin, "stop": "unknown opcode", "opcode": opcode})
                break
            args = list(rom[position:position + size]); position += size
            event = {"offset": origin, "opcode": opcode, "args": args}
            events.append(event)
            if opcode == 0:
                break
            if opcode in (4, 8):
                target = args[0] | args[1] << 8
                if opcode == 4:
                    if return_to is not None:
                        event["stop"] = "nested native single-slot script call"; break
                    return_to = position
                position = gbc_disasm.rom_offset(bank if target >= 0x4000 else 0, target)
            elif opcode == 6:
                if return_to is None:
                    event["stop"] = "external script return"; break
                position, return_to = return_to, None
            elif opcode == 10:
                loop = position
            elif opcode == 12:
                # One structural iteration inventories command ownership; no timing claim.
                event["structural_loop_start"] = loop
            elif opcode in (36, 38):
                event["native_function"] = args[0] | args[1] << 8
                event["state_effects"] = "unresolved; conditional gate retained"
        result.append({"bank": bank, "address": address, "offset": start, "events": events})
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inventory", type=Path, default=ROOT / "TestOutput/gbc-inventory/inventory.json")
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12-graphics/graphics.json")
    parser.add_argument("--thps1-captures", type=Path)
    args = parser.parse_args()
    inventory = json.loads(args.inventory.read_text(encoding="utf-8"))
    by_hash = {record["sha256"]: record for record in inventory["roms"]}
    report = {"schema_version": 1, "games": {name: inspect(common.load_source(by_hash[p["sha256"]]), p)
              for name, p in PROFILES.items()}}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    for name, profile in PROFILES.items():
        rom = common.load_source(by_hash[profile["sha256"]])
        write_images(rom, report["games"][name], args.output.parent / name)
        if name == "thps1":
            report["games"][name]["display_scripts"] = thps1_scripts(rom, report["games"][name])
            report["games"][name]["initial_script_bound_screens"] = thps1_bound_screens(rom, report["games"][name], args.output.parent / name)
            report["games"][name]["native_owner_survey"] = thps1_bound_screens(rom, report["games"][name],
                args.output.parent / "thps1-native-owners", thps1_native_owners(rom, report["games"][name]))
            native = report["games"][name]["native_owner_survey"]
            report["games"][name]["bound_screens"] = native
            contexts = []
            for primary in native:
                contexts.append({key: value for key, value in primary.items() if key != "otherSelectorEvidence"})
                contexts.extend(primary["otherSelectorEvidence"])
            contexts = thps1_bound_screens(rom, report["games"][name], args.output.parent / "thps1-native-owners", contexts, write_png=False)
            report["games"][name]["owner_selector_contexts"] = contexts
            for primary in native:
                assert all(context["referencedContentSha256"] == primary["referencedContentSha256"]
                           for context in contexts if context["mapIndex"] == primary["mapIndex"])
            report["games"][name]["coverage"] = {"staticMapDescriptors": 58, "romBackedMaps": 53,
                                                    "nullMapDescriptors": 5, "sourceBoundBackgrounds": 52,
                                                    "romMapsWithoutProvenGraphicsOwnership": 1,
                                                    "unresolvedRomMapIndices": [2], "selectorContexts": 103}
            report["games"][name]["source_excerpts"] = common.write_excerpts(rom, args.output.parent, [
                ("thps1-static-map-loader", 0xAF1, 0xCA9),
                ("thps1-scrolling-map-loader", 0xCA9, 0xE20),
                ("thps1-display-script-interpreter", 0x1B8B, 0x1D69),
                ("thps1-palette-copy-and-fade", 0x106D9, 0x107B5),
                ("thps1-correlated-transfer-map-palette-selectors", 0x14478, 0x144F4),
                ("thps1-mode-script-selector", 0x18A47, 0x18A79),
                ("thps1-skater-script-selector", 0x19313, 0x19342),
                ("thps1-second-skater-script-selector", 0x1960D, 0x19637),
                ("thps1-boolean-map-selector", 0x17934, 0x17943),
                ("thps1-native-map-41-42-selector", 0x1A63E, 0x1A64D),
                ("thps1-native-map-43-44-selector", 0x1A9D0, 0x1A9DF),
            ])
        else:
            report["games"][name]["source_excerpts"] = common.write_excerpts(rom, args.output.parent, [
                ("thps2-lzss-initializer-and-decoder", 0x32C8, 0x354B),
                ("thps2-portrait-selector", 0x18805, 0x18839),
            ])
    if args.thps1_captures:
        rom = common.load_source(by_hash[PROFILES["thps1"]["sha256"]])
        report["thps1_capture_comparisons"] = compare_thps1_captures(report["games"]["thps1"], rom, args.thps1_captures, args.output.parent / "thps1-native-owners")
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    for name, game in report["games"].items():
        invalid = [row["index"] for row in game["byte_index_domain_descriptors"]
                   if not row["count"] or not row["destination_in_vram"] or not row["destination_aligned"]]
        print(name, "first invalid-shaped descriptor", invalid[0] if invalid else None,
              "valid-shaped", 256 - len(invalid))
    print(args.output)


if __name__ == "__main__":
    main()

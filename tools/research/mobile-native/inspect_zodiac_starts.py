#!/usr/bin/env python3
"""Static Zodiac authored start records and their source selection/heading transforms."""
import hashlib
import json
from pathlib import Path
import struct

import capstone
from inspect_zodiac_lvc import zodiac_contents
from inspect_zodiac_native import arm_resource, NAMES
from inspect_zodiac_model_poses import sincos, Q
from inspect_zodiac_projection import native_project
from inspect_zodiac_raster_origin import veneer


def main():
    arm, _, _ = arm_resource(next(zodiac_contents(Path("Sample/Builds/mobile-catalog.json")).rglob("*.prc")).read_bytes())
    assert veneer(arm, 0x5820) == 0x83E61
    assert veneer(arm, 0x5F2D8) == 0x83EF9
    assert veneer(arm, 0xE470) == 0x88105
    assert struct.unpack_from("<I", arm, 0x83EC8)[0] == struct.unpack_from("<I", arm, 0x83FE4)[0] == 0x1CEF04
    out = Path("output/mobile-zodiac-starts"); out.mkdir(parents=True, exist_ok=True)
    ranges = [("level_table_loader", 0x5568, 0x55A4, False), ("collision_header_copy", 0x83E60, 0x83ECC, True),
              ("start_selector", 0x83EF8, 0x83FE4, True), ("mode_selects_mask", 0x29838, 0x29870, False),
              ("stored_start_conversion", 0x5F138, 0x5F1B8, False), ("position_and_heading_setter", 0x5F7BC, 0x5F888, False),
              ("heading_matrix_rotation", 0x3FC0, 0x4064, False)]
    evidence = []
    for name, start, end, thumb in ranges:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_THUMB if thumb else capstone.CS_MODE_ARM)
        text = "\n".join(f"{i.address:08x} {i.mnemonic} {i.op_str}" for i in decoder.disasm(arm[start:end], start))
        (out / (name + ".txt")).write_text(text + "\n")
        evidence.append({"name": name, "offset": start, "end": end, "thumb": thumb, "sha256": hashlib.sha256(arm[start:end]).hexdigest()})
    table = struct.unpack_from("<1025i", arm, 0x91194)
    levels = []
    for index, name in enumerate(NAMES):
        parent = 0xA39D0 + index * 60
        header = struct.unpack_from("<I", arm, parent + 52)[0]
        pointers = struct.unpack_from("<10I", arm, header + 8)
        first = pointers[-1]
        limit = min([len(arm)] + [pointer for pointer in pointers if pointer > first])
        offset, rows = first, []
        while True:
            assert offset + 4 <= limit and len(rows) < 65536
            flags = struct.unpack_from("<I", arm, offset)[0]
            if not flags: break
            assert offset + 16 <= limit
            heading = arm[offset + 4]
            xyz = struct.unpack_from("<3h", arm, offset + 8)
            raw_xyz = [coordinate << 8 for coordinate in xyz]
            sine, cosine = sincos(heading * 16, table)
            orientation = [[cosine, sine, 0], [-sine, cosine, 0], [0, 0, Q]]
            origin = struct.unpack_from("<2i", arm, 0xF8C2C + index * 0x1624 + 0x161C)
            rows.append({"index": len(rows), "offset": offset, "flags": flags, "heading": heading,
                         "reserved_before_xyz": arm[offset + 5:offset + 8].hex(), "stored_xyz": xyz,
                         "raw_world_xyz": raw_xyz, "reserved_after_xyz": arm[offset + 14:offset + 16].hex(),
                         "orientation_q30": orientation, "projected_base": native_project(raw_xyz, origin),
                         "raw_hex": arm[offset:offset + 16].hex()})
            offset += 16
        selections = {str(mask): next((row["index"] for row in rows if row["flags"] & mask), None) for mask in (1, 2)}
        levels.append({"index": index, "name": name, "collision_header": header, "table_offset": first,
                       "terminal_offset": offset, "table_sha256": hashlib.sha256(arm[first:offset + 4]).hexdigest(),
                       "starts": rows, "initial_mask_selections": selections})
    result = {"arm_sha256": hashlib.sha256(arm).hexdigest(), "code": evidence, "levels": levels,
              "record_count": sum(len(level["starts"]) for level in levels),
              "selection": "First record matching requested mask when no nearest-position pointer is supplied. Source constructor uses mask1 for mode0 and mask2 otherwise.",
              "heading": "Unsigned heading byte *16 in a 4096-step turn, applied to identity by ARM0x3FC0; no FPS implied",
              "scope": "Authored start position and heading; runtime physics, later state rotations and clipping are not simulated"}
    (out / "starts.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps({key: value for key, value in result.items() if key not in ("levels", "code")}, indent=2))
    for level in levels:
        print(level["name"], len(level["starts"]), level["initial_mask_selections"])


if __name__ == "__main__":
    main()

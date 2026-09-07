#!/usr/bin/env python3
"""Preserve bounded static evidence for Zodiac's update-driven animation clock.

This inventories source instructions only; it does not execute game code or
claim a wall-clock playback rate. Follow-up must establish the update scheduler.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

import capstone
from inspect_zodiac_lvc import zodiac_contents
from inspect_zodiac_native import arm_resource, ARM_SHA


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-animation-clock"))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob("*.prc")).read_bytes())
    assert hashlib.sha256(arm).hexdigest() == ARM_SHA
    ranges = {
        "clock_constructor": (0x7FA04, 0x7FA5C, "thumb"),
        "clock_update": (0x7FBB4, 0x7FDDC, "thumb"),
        "clip_selection": (0x7FDF8, 0x7FEB2, "thumb"),
        "s3d_callback": (0x8ECE4, 0x8ED00, "thumb"),
        "rider_update": (0x60124, 0x60154, "arm"),
        "active_rider_update": (0x60164, 0x601FC, "arm"),
        "clip_default_rate": (0x18C20, 0x18C60, "arm"),
        "rate_setter": (0x18480, 0x184A0, "arm"),
        "rate_override_157": (0x19224, 0x19244, "arm"),
        "rate_override_64": (0x20C0C, 0x20C34, "arm"),
        "scheduler_calls": (0x51A20, 0x51AE0, "arm"),
    }
    records = []
    args.output.mkdir(parents=True, exist_ok=True)
    for name, (start, end, mode) in ranges.items():
        decoder = capstone.Cs(capstone.CS_ARCH_ARM,
                              capstone.CS_MODE_THUMB if mode == "thumb" else capstone.CS_MODE_ARM)
        decoder.skipdata = True
        code = arm[start:end]
        instructions = [f"{i.address:08x} {i.mnemonic} {i.op_str}" for i in decoder.disasm(code, start)]
        (args.output / (name + ".txt")).write_text("\n".join(instructions) + "\n")
        records.append({"name": name, "start": start, "end": end, "mode": mode,
                        "sha256": hashlib.sha256(code).hexdigest(), "instructions": instructions})
    assert 0xDEAC + 12 + struct.unpack_from("<I", arm, 0xDEB8)[0] == 0x7FBB5
    assert 0xE480 + 12 + struct.unpack_from("<I", arm, 0xE48C)[0] == 0x7FDF9
    vtable = struct.unpack_from("<I", arm, 0x8ECE0)[0]
    assert struct.unpack_from("<I", arm, vtable)[0] == 0x8ECE5
    report = {"arm_sha256": ARM_SHA, "clock_fractional_bits": 8,
              "constructor_step": 128, "rider_clip_reset_step": 128,
              "known_override_steps": [64, 157], "callback_vtable": vtable,
              "wall_clock_rate_proven": False, "ranges": records}
    (args.output / "evidence.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps({key: value for key, value in report.items() if key != "ranges"}, indent=2))


if __name__ == "__main__":
    main()

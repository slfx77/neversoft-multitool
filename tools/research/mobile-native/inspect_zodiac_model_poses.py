#!/usr/bin/env python3
"""Static Zodiac S3D pose reference from original PRC/data; never executes game code.

The integer reference directly transcribes the three native row operations.
NumPy's independent analytic Euler product checks their signs/order on every
observed rigid record. Stored frame XYZ is an anchor subtracted after rotation
and part translation; its fourth byte is retained without interpretation.
"""
import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import struct

import numpy as np
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc, decode_gba_lz
from inspect_zodiac_native import arm_resource, ARM_SHA


Q = 1 << 30
BANK_SHA = "8b20e9e22a1c902f7e8836d9fd38aff03f049ed529659a4158a4033a1c888ea3"
RANGES = {
    "frame_selection_and_rotation": (0x8F424, 0x8F530, "thumb"),
    "matrix_builder": (0x87F8C, 0x87FF4, "thumb"),
    "axis_operations": (0x4064, 0x4240, "arm"),
    "quarter_wave_lookup": (0x426C, 0x4398, "arm"),
    "matrix_multiply": (0x3D5C, 0x3E6C, "arm"),
    "frame_anchor_projection": (0x7E1F0, 0x7E414, "arm"),
    "rigid_part_projection": (0x7E648, 0x7E810, "arm"),
    "signed_vertex_projection": (0x7F89C, 0x7F9A0, "arm"),
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def signed10(value):
    value &= 1023
    return value - 1024 if value & 512 else value


def fields(word):
    return tuple(signed10(word >> shift) for shift in (0, 10, 20))


def sincos(angle, table):
    quadrant, offset = (angle >> 10) & 3, angle & 1023
    sine, cosine = table[offset], table[1024 - offset]
    return ((sine, cosine), (cosine, -sine), (-sine, -cosine), (-cosine, sine))[quadrant]


def native_matrix(word, table):
    """0x87F8C: B via0x4100, A via0x4064, C via0x41A4; Q30 rows."""
    a, b, c = (value * 4 for value in fields(word))
    matrix = [[Q, 0, 0], [0, Q, 0], [0, 0, Q]]
    sine, cosine = sincos(b, table)
    first, last = matrix[0][:], matrix[2][:]
    matrix[0] = [(x * cosine - z * sine) >> 30 for x, z in zip(first, last)]
    matrix[2] = [(x * sine + z * cosine) >> 30 for x, z in zip(first, last)]
    sine, cosine = sincos(a, table)
    middle, last = matrix[1][:], matrix[2][:]
    matrix[1] = [(y * cosine + z * sine) >> 30 for y, z in zip(middle, last)]
    matrix[2] = [(-y * sine + z * cosine) >> 30 for y, z in zip(middle, last)]
    sine, cosine = sincos(c, table)
    first, middle = matrix[0][:], matrix[1][:]
    matrix[0] = [(x * cosine + y * sine) >> 30 for x, y in zip(first, middle)]
    matrix[1] = [(-x * sine + y * cosine) >> 30 for x, y in zip(first, middle)]
    return np.asarray(matrix, dtype=np.int64)


def analytic_matrix(word):
    a, b, c = (-value * math.tau / 1024 for value in fields(word))
    rx = np.array([[1, 0, 0], [0, math.cos(a), -math.sin(a)], [0, math.sin(a), math.cos(a)]])
    ry = np.array([[math.cos(b), 0, math.sin(b)], [0, 1, 0], [-math.sin(b), 0, math.cos(b)]])
    rz = np.array([[math.cos(c), -math.sin(c), 0], [math.sin(c), math.cos(c), 0], [0, 0, 1]])
    return rz @ rx @ ry


def model_payloads(bank):
    offsets = struct.unpack_from("<6I", bank)
    assert offsets[0] == 24 and list(offsets) == sorted(offsets)
    for index, start in enumerate(offsets):
        end = offsets[index + 1] if index + 1 < 6 else len(bank)
        source = bank[start:end]
        data, used = decode_gba_lz(source) if source[0] == 0x10 else (source, len(source))
        assert len(source) - used <= 3 and not any(source[used:])
        assert data[:4] == b"S3D\x06"
        yield index, start, data


def inspect_model(index, start, data, table, positions_path=None, alternate_part=None):
    words = struct.unpack_from("<19I", data)
    stride, pose, remap = words[1], words[9], words[6]
    assert (remap - pose) % stride == 0
    frames = (remap - pose) // stride
    counts = list(data[16:20])
    matrix_digest, position_digest = hashlib.sha256(), hashlib.sha256()
    opaque, anchors = Counter(), Counter()
    rigid_count, rotated_count, maximum_matrix_error, max_displacement = 0, 0, 0, 0
    samples, position_records = [], []
    sample_frames = {0, min(1, frames - 1), frames // 2, frames - 1}
    for frame in range(frames):
        base = pose + frame * stride
        anchor = np.array(struct.unpack_from("<3b", data, base), dtype=np.int64)
        opaque[data[base + 3]] += 1
        anchors[tuple(int(x) for x in anchor)] += 1
        parts, all_positions = [], []
        for part, count in enumerate(counts):
            if count == 0:
                continue
            static = words[10 + part]
            vertex_offset = words[18] if alternate_part == part else static if static else base + words[14 + part]
            vertices = np.frombuffer(data[vertex_offset:vertex_offset + count * 3], dtype=np.int8).astype(np.int64).reshape(-1, 3)
            detail = {"part": part, "vertex_count": count, "static_offset": static}
            if static:
                record = base + words[14 + part]
                tx, ty, tz, pad, raw = struct.unpack_from("<3bBI", data, record)
                matrix = native_matrix(raw, table)
                maximum_matrix_error = max(maximum_matrix_error, float(np.max(np.abs(matrix / Q - analytic_matrix(raw)))))
                translated = vertices @ matrix.T + (np.array([tx, ty, tz]) - anchor) * Q
                max_displacement = max(max_displacement, float(np.max(np.linalg.norm(vertices @ matrix.T / Q - vertices, axis=1))))
                matrix_digest.update(matrix.astype("<i4").tobytes())
                rigid_count += 1
                rotated_count += raw != 0
                detail.update({"record_offset": record, "translation": [tx, ty, tz], "pad": pad,
                               "raw_rotation": raw, "signed_angles": fields(raw), "matrix_q30": matrix.tolist()})
            else:
                translated = (vertices - anchor) * Q
            all_positions.append(translated)
            parts.append(detail)
        complete = np.concatenate(all_positions).astype("<i8")
        position_digest.update(complete.tobytes())
        if positions_path is not None:
            position_records.append(complete.tobytes())
        if frame in sample_frames:
            samples.append({"frame": frame, "anchor": anchor.tolist(), "opaque_fourth_byte": data[base + 3],
                            "parts": parts, "positions_q30": complete.tolist()})
    if positions_path is not None:
        positions_path.write_bytes(b"".join(position_records))
    assert maximum_matrix_error < 5e-9
    return {"index": index, "bank_offset": start, "sha256": sha(data), "frames": frames,
            "vertex_counts": counts, "rigid_records": rigid_count, "nonzero_rotations": rotated_count,
            "nonzero_anchor_frames": frames - anchors.get((0, 0, 0), 0),
            "anchor_ranges": [[min(a[i] for a in anchors), max(a[i] for a in anchors)] for i in range(3)],
            "opaque_fourth_bytes": dict(sorted(opaque.items())), "matrix_sha256": matrix_digest.hexdigest(),
            "positions_q30_sha256": position_digest.hexdigest(), "maximum_analytic_matrix_error": maximum_matrix_error,
            "maximum_rotation_displacement_model_units": max_displacement, "samples": samples}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--json", type=Path, default=Path("output/mobile-zodiac-model-poses.json"))
    parser.add_argument("--binary-directory", type=Path, help="Also preserve all frames' model-local Q30 XYZ int64 triples")
    parser.add_argument("--disassembly", type=Path, help="Optional capstone static instruction evidence")
    parser.add_argument("--alternate-part", action="store_true", help="Include native part2 replacement used by full outfits28/29")
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    prc_path = next(contents.rglob("*.prc"))
    prc = prc_path.read_bytes()
    arm, arm_offset, arm_size = arm_resource(prc)
    bank = next(decode_lvc(encoded)[0] for name, _, encoded in lvc_members(contents) if name == "modldata.lvc")
    assert sha(bank) == BANK_SHA
    table_bytes = arm[0x91194:0x92198]
    table = struct.unpack("<1025i", table_bytes)
    formula = tuple(math.floor(math.sin(i * math.pi / 2048) * Q) for i in range(1025))
    assert table == formula
    if args.binary_directory:
        args.binary_directory.mkdir(parents=True, exist_ok=True)
    records = [inspect_model(index, start, data, table, args.binary_directory / f"model_{index:02}_positions_q30.bin" if args.binary_directory else None)
               for index, start, data in model_payloads(bank)]
    evidence = [{"name": name, "start": start, "end": end, "mode": mode, "sha256": sha(arm[start:end])}
                for name, (start, end, mode) in RANGES.items()]
    if args.disassembly:
        from capstone import Cs, CS_ARCH_ARM, CS_MODE_ARM, CS_MODE_THUMB
        lines = []
        for row in evidence:
            lines.append(f"\n{row['name']} [{row['start']:#x},{row['end']:#x}) SHA256 {row['sha256']}")
            decoder = Cs(CS_ARCH_ARM, CS_MODE_ARM if row["mode"] == "arm" else CS_MODE_THUMB)
            decoder.skipdata = True
            lines.extend(f"{i.address:08x} {i.mnemonic} {i.op_str}" for i in decoder.disasm(arm[row["start"]:row["end"]], row["start"]))
        args.disassembly.parent.mkdir(parents=True, exist_ok=True)
        args.disassembly.write_text("\n".join(lines), encoding="utf-8")
    result = {"prc": str(prc_path), "prc_sha256": sha(prc), "arm_sha256": ARM_SHA,
              "armz_offset": arm_offset, "armz_size": arm_size, "model_bank_sha256": sha(bank),
              "table_offset": 0x91194, "table_entries": len(table), "table_sha256": sha(table_bytes),
              "table_matches_floor_sine_q30": True, "source_evidence": evidence,
              "position_convention": "row-major Rz(-C) Rx(-A) Ry(-B) * vertex + part_translation - signed_frame_xyz; source model axes/units",
              "export_scope": "Model-local source geometry before camera transform, integer viewport projection and rasterizer quantization",
              "models": records}
    if args.alternate_part:
        index, start, data = next(model_payloads(bank))
        result["alternate_part2"] = inspect_model(index, start, data, table,
            args.binary_directory / "model_00_alternate2_positions_q30.bin" if args.binary_directory else None, 2)
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"models": len(records), "frames": sum(m["frames"] for m in records),
                      "rigid_records": sum(m["rigid_records"] for m in records),
                      "nonzero_anchor_frames": sum(m["nonzero_anchor_frames"] for m in records),
                      "maximum_analytic_matrix_error": max(m["maximum_analytic_matrix_error"] for m in records),
                      "reference": str(args.json)}, indent=2))


if __name__ == "__main__":
    main()

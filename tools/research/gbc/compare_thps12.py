#!/usr/bin/env python3
"""Bounded static THPS1/THPS2 comparison; candidates are not asset identifications."""

from __future__ import annotations

import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile


ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tools/reverse-engineering/gbc"))
import gbc_disasm


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def location(offset: int) -> dict:
    return {"offset": offset, "bank": offset // 16384,
            "address": offset if offset < 16384 else 0x4000 + offset % 16384}


def load_source(record: dict) -> bytes:
    first = record["sources"][0]
    with zipfile.ZipFile(first["archive"]) as archive:
        rom = archive.read(first["member"])
    if sha(rom) != record["sha256"]:
        raise ValueError("ROM identity differs from source inventory")
    return rom


def pointer_candidates(rom: bytes) -> list[dict]:
    """Report long runs of syntactically valid banked pointer records only."""
    result = []
    bank_count = len(rom) // 16384
    for layout in ("bank-u16le", "u16le-bank"):
        for alignment in range(3):
            run: list[dict] = []

            def flush() -> None:
                if len(run) >= 12 and len({p["target_offset"] for p in run}) >= 4:
                    result.append({"layout": layout, **location(run[0]["offset"]),
                                   "count": len(run), "entries": list(run),
                                   "status": "Untyped syntactic candidate; code consumer not established."})
                run.clear()

            for offset in range(alignment, len(rom) - 2, 3):
                a, b, c = rom[offset:offset + 3]
                bank, address = (a, b | c << 8) if layout == "bank-u16le" else (c, a | b << 8)
                if 0 < bank < bank_count and 0x4000 <= address < 0x8000:
                    target = bank * 16384 + address - 0x4000
                    run.append({"offset": offset, "target_bank": bank, "target_address": address,
                                "target_offset": target, "target_prefix_hex": rom[target:target + 16].hex()})
                else:
                    flush()
            flush()
    return sorted(result, key=lambda r: (r["offset"], r["layout"]))


def common_bank0_ranges(first: bytes, second: bytes) -> list[dict]:
    """Find maximal byte-identical bank-zero spans, without code/data inference."""
    a, b = first[:16384], second[:16384]
    anchors: dict[bytes, list[int]] = defaultdict(list)
    for offset in range(len(b) - 31):
        window = b[offset:offset + 32]
        if len(set(window)) > 4:
            anchors[window].append(offset)
    result = []
    covered: dict[int, int] = {}
    for start_a in range(len(a) - 31):
        for start_b in anchors.get(a[start_a:start_a + 32], []):
            diagonal = start_b - start_a
            if covered.get(diagonal, -1) >= start_a:
                continue
            end_a, end_b = start_a + 32, start_b + 32
            while end_a < len(a) and end_b < len(b) and a[end_a] == b[end_b]:
                end_a += 1
                end_b += 1
            covered[diagonal] = end_a - 32
            if end_a - start_a >= 64:
                result.append({"thps1_offset": start_a, "thps2_offset": start_b,
                               "size": end_a - start_a, "sha256": sha(a[start_a:end_a]),
                               "prefix_hex": a[start_a:start_a + 16].hex()})
    return sorted(result, key=lambda r: (-r["size"], r["thps1_offset"], r["thps2_offset"]))


def inspect(rom: bytes) -> dict:
    bank_hashes: dict[str, list[int]] = defaultdict(list)
    for bank in range(len(rom) // 16384):
        bank_hashes[sha(rom[bank * 16384:(bank + 1) * 16384])].append(bank)
    strings = [{**location(match.start()), "text": match.group().decode("ascii")}
               for match in re.finditer(rb"[ -~]{5,}", rom)
               if sum(c in b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz" for c in match.group()) >= 4]
    relevant_pattern = re.compile(
        r"hawk|activision|natsume|tose|copyright|skater|program|design|audio|music|sound|"
        r"warehouse|school|mall|downhill|chicago|minneapolis|new york|venice|hangar|"
        r"bullring|skate|engine|credit|seattle|burnquist|steamer|muska|campbell|"
        r"mullen|koston|thomas|glifberg|lasek|caballero|\(c\)", re.IGNORECASE)
    patterns = {
        "absolute_store_2000": b"\xEA\x00\x20",
        "absolute_store_2100": b"\xEA\x00\x21",
        "absolute_store_3000": b"\xEA\x00\x30",
        "ldh_vram_bank_ff4f": b"\xE0\x4F",
        "ldh_dma_ff46": b"\xE0\x46",
        "ldh_hdma_ff55": b"\xE0\x55",
        "ldh_palette_index_ff68": b"\xE0\x68",
        "ldh_palette_data_ff69": b"\xE0\x69",
        "ldh_obj_palette_index_ff6a": b"\xE0\x6A",
        "ldh_obj_palette_data_ff6b": b"\xE0\x6B",
    }
    return {
        "size": len(rom), "sha256": sha(rom),
        "bank_count": len(rom) // 16384, "unique_bank_count": len(bank_hashes),
        "duplicate_banks": [{"sha256": key, "banks": banks} for key, banks in bank_hashes.items() if len(banks) > 1],
        "bank_hashes": [{"sha256": key, "banks": banks} for key, banks in bank_hashes.items()],
        "entry_hex": rom[0x100:0x104].hex(),
        "startup_150_hex": rom[0x150:0x250].hex(),
        "strings": strings,
        "relevant_strings": [s for s in strings if relevant_pattern.search(s["text"])],
        "byte_pattern_hits": {
            name: [{**location(match.start()), "context_hex": rom[max(0, match.start() - 12):match.end() + 12].hex()}
                   for match in re.finditer(re.escape(pattern), rom)]
            for name, pattern in patterns.items()
        },
        "pointer_table_candidates": pointer_candidates(rom),
    }


def audio_relocation_span(first: bytes, second: bytes) -> dict:
    """Compare observed audio code after the two slightly different initializers."""
    a, b, count = 0x404C, 0x4051, 0
    # 474A is the source-referenced u16 command dispatch table, not code.
    while a < 0x474A and b < 0x474F:
        ia, ib = gbc_disasm.decode(first, a), gbc_disasm.decode(second, b)
        translated = bytearray(ia.raw)
        if ia.size == 3:
            value = int.from_bytes(ia.raw[1:], "little")
            if 0xDEE0 <= value <= 0xDFFF:
                translated[1:] = (value - 0x1000).to_bytes(2, "little")
            elif 0x404C <= value < 0x8000:
                translated[1:] = (value + 5).to_bytes(2, "little")
        if bytes(translated) != ib.raw:
            break
        count += 1
        a += ia.size
        b += ib.size
    return {
        "thps1_start": 0x404C, "thps2_start": 0x4051,
        "instruction_count": count, "byte_size": a - 0x404C,
        "transform": "Absolute 16-bit operands DEE0..DFFF minus 1000; 404C..7FFF plus 5; all other bytes unchanged.",
        "thps1_sha256": sha(first[0x404C:a]), "thps2_sha256": sha(second[0x4051:b]),
        "end_at_dispatch_table": a == 0x474A and b == 0x474F,
        "thps1_end": a, "thps2_end": b,
        "dispatch_tables": [
            {"thps1_offset": base, "thps2_offset": base + 5, "count": size,
             "thps1_targets": [int.from_bytes(first[base + j * 2:base + j * 2 + 2], "little") for j in range(size)],
             "thps2_targets": [int.from_bytes(second[base + 5 + j * 2:base + 7 + j * 2], "little") for j in range(size)],
             "all_targets_relocated_by_five": all(
                 int.from_bytes(first[base + j * 2:base + j * 2 + 2], "little") + 5 ==
                 int.from_bytes(second[base + 5 + j * 2:base + 7 + j * 2], "little") for j in range(size))}
            # The second table physically ends at its first target (488B), so
            # it contains 28 entries although the bytecode masks a 5-bit index.
            for base, size in [(0x474A, 12), (0x4853, 28)]
        ],
    }


def write_excerpts(rom: bytes, destination: Path, ranges: list[tuple[str, int, int]]) -> list[dict]:
    excerpts = []
    for name, start, end in ranges:
        offset, lines = start, []
        while offset < end:
            instruction = gbc_disasm.decode(rom, offset)
            lines.append(instruction.text())
            offset += instruction.size
        path = destination / f"{name}.txt"
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        excerpts.append({"file": path.name, "offset": start, "size": offset - start,
                         "source_sha256": sha(rom[start:offset]),
                         "note": "Linear source excerpt; labels denote inspected entry points, not full reachability or code/data classification."})
    return excerpts


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inventory", type=Path, default=ROOT / "TestOutput/gbc-inventory/inventory.json")
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12/comparison.json")
    args = parser.parse_args()
    inventory = json.loads(args.inventory.read_text(encoding="utf-8"))
    by_hash = {record["sha256"]: record for record in inventory["roms"]}
    records = [by_hash[identity] for identity in (
        "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c",
        "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3",
    )]
    first, second = [load_source(record) for record in records]
    a, b = inspect(first), inspect(second)
    b_banks = {r["sha256"]: r["banks"] for r in b["bank_hashes"]}
    report = {
        "schema_version": 1,
        "scope": "Literal static evidence. Byte patterns and untyped pointer candidates may occur in data; no asset decoder is implied.",
        "thps1": a, "thps2": b,
        "shared_banks": [
            {"sha256": row["sha256"], "thps1_banks": row["banks"], "thps2_banks": b_banks[row["sha256"]]}
            for row in a["bank_hashes"] if row["sha256"] in b_banks
        ],
        "bank0_identical_ranges_at_least_64_bytes": common_bank0_ranges(first, second),
        "bank1_audio_relocation_span": audio_relocation_span(first, second),
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    report["source_excerpts"] = {
        "thps1": write_excerpts(first, args.output.parent, [
            ("thps1-bank-vectors", 0, 0x38), ("thps1-startup", 0x150, 0x33C),
            ("thps1-audio-entry", 0x4000, 0x48A0),
            ("thps1-palette-upload", 0x58A, 0x5F9),
            ("thps1-transfer-producer", 0x705, 0x97B),
            ("thps1-transfer-consumer", 0x97B, 0xAF1),
            ("thps1-dma-copy", 0x11B7, 0x11F1),
        ]),
        "thps2": write_excerpts(second, args.output.parent, [
            ("thps2-bank-vectors", 0, 0x38), ("thps2-startup", 0x150, 0x359),
            ("thps2-audio-entry", 0x4000, 0x48A5),
            ("thps2-palette-upload", 0x58E, 0x5FD),
            ("thps2-transfer-producer", 0x680, 0x869),
            ("thps2-transfer-consumer", 0x869, 0xA35),
            ("thps2-dma-copy", 0x1170, 0x11AA),
            ("thps2-bank-switch-helpers", 0x12C2, 0x12E1),
        ]),
    }
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"shared_banks": len(report["shared_banks"]),
                      "common_bank0_ranges": len(report["bank0_identical_ranges_at_least_64_bytes"]),
                      "thps1_pointer_candidates": len(a["pointer_table_candidates"]),
                      "thps2_pointer_candidates": len(b["pointer_table_candidates"])}, indent=2))
    print(args.output)


if __name__ == "__main__":
    main()

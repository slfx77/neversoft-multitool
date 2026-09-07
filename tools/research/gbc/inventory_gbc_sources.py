#!/usr/bin/env python3
"""Read-only ZIP/member/header census of the supplied Tony Hawk GBC collection.

No archive member is extracted. The default input names are the user's five
archives; positional arguments can select another collection. Header fields and
checksum formulas follow Pan Docs, The Cartridge Header:
https://github.com/gbdev/pandocs/blob/master/src/The_Cartridge_Header.md
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
from pathlib import Path
import zlib
import zipfile


ROOT = Path(__file__).resolve().parents[3]
DEFAULT_NAMES = (
    "Tony Hawk's Pro Skater (USA, Europe).zip",
    "Tony Hawk's Pro Skater 2 (USA, Europe) (1).zip",
    "Tony Hawk's Pro Skater 2 (USA, Europe).zip",
    "Tony Hawk's Pro Skater 3 (USA, Europe) (1).zip",
    "Tony Hawk's Pro Skater 3 (USA, Europe).zip",
)
LOGO = bytes.fromhex(
    "CE ED 66 66 CC 0D 00 0B 03 73 00 83 00 0C 00 0D "
    "00 08 11 1F 88 89 00 0E DC CC 6E E6 DD DD D9 99 "
    "BB BB 67 63 6E 0E EC CC DD DC 99 9F BB B9 33 3E"
)
MAPPERS = {
    0x00: "ROM ONLY", 0x01: "MBC1", 0x02: "MBC1+RAM",
    0x03: "MBC1+RAM+BATTERY", 0x05: "MBC2", 0x06: "MBC2+BATTERY",
    0x08: "ROM+RAM", 0x09: "ROM+RAM+BATTERY", 0x0B: "MMM01",
    0x0C: "MMM01+RAM", 0x0D: "MMM01+RAM+BATTERY",
    0x0F: "MBC3+TIMER+BATTERY", 0x10: "MBC3+TIMER+RAM+BATTERY",
    0x11: "MBC3", 0x12: "MBC3+RAM", 0x13: "MBC3+RAM+BATTERY",
    0x19: "MBC5", 0x1A: "MBC5+RAM", 0x1B: "MBC5+RAM+BATTERY",
    0x1C: "MBC5+RUMBLE", 0x1D: "MBC5+RUMBLE+RAM",
    0x1E: "MBC5+RUMBLE+RAM+BATTERY", 0x20: "MBC6",
    0x22: "MBC7+SENSOR+RUMBLE+RAM+BATTERY", 0xFC: "POCKET CAMERA",
    0xFD: "BANDAI TAMA5", 0xFE: "HuC3", 0xFF: "HuC1+RAM+BATTERY",
}
ROM_SIZES = {code: 32768 << code for code in range(9)}
ROM_SIZES.update({0x52: 72 * 16384, 0x53: 80 * 16384, 0x54: 96 * 16384})
RAM_SIZES = {0: 0, 2: 8192, 3: 32768, 4: 131072, 5: 65536}


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def ascii_field(data: bytes) -> str:
    return data.rstrip(b"\0 ").decode("ascii", errors="backslashreplace")


def header(rom: bytes) -> dict:
    if len(rom) < 0x150:
        return {"error": "File is shorter than the cartridge header."}
    cgb_flag = rom[0x143]
    header_sum = 0
    for value in rom[0x134:0x14D]:
        header_sum = (header_sum - value - 1) & 255
    global_sum = (sum(rom) - rom[0x14E] - rom[0x14F]) & 65535
    expected_rom_size = ROM_SIZES.get(rom[0x148])
    return {
        "source_offset": 0x100,
        "source_size": 0x50,
        "source_hex": rom[0x100:0x150].hex(),
        "entry_point_hex": rom[0x100:0x104].hex(),
        "nintendo_logo_matches": rom[0x104:0x134] == LOGO,
        "cgb_boot_logo_matches": rom[0x104:0x11C] == LOGO[:24],
        # Keep both representations; older titles can occupy manufacturer bytes.
        "title_11": ascii_field(rom[0x134:0x13F]),
        "title_15": ascii_field(rom[0x134:0x143]),
        "title_region_hex": rom[0x134:0x144].hex(),
        "manufacturer_code": ascii_field(rom[0x13F:0x143]),
        "cgb_flag": cgb_flag,
        "cgb_mode_requested": bool(cgb_flag & 128),
        "cgb_flag_meaning": {
            0x80: "CGB enhanced; monochrome compatible",
            0xC0: "CGB only designation",
        }.get(cgb_flag, "Other value; inspect raw flag"),
        "new_licensee_code": ascii_field(rom[0x144:0x146]),
        "sgb_flag": rom[0x146],
        "cartridge_type": rom[0x147],
        "mapper": MAPPERS.get(rom[0x147], "Unknown"),
        "rom_size_code": rom[0x148],
        "declared_rom_size": expected_rom_size,
        "declared_rom_banks_16k": expected_rom_size // 16384 if expected_rom_size else None,
        "rom_size_matches": len(rom) == expected_rom_size,
        "ram_size_code": rom[0x149],
        "declared_ram_size": RAM_SIZES.get(rom[0x149]),
        "destination_code": rom[0x14A],
        "old_licensee_code": rom[0x14B],
        "revision": rom[0x14C],
        "stored_header_checksum": rom[0x14D],
        "computed_header_checksum": header_sum,
        "header_checksum_matches": header_sum == rom[0x14D],
        "stored_global_checksum": int.from_bytes(rom[0x14E:0x150], "big"),
        "computed_global_checksum": global_sum,
        "global_checksum_matches": global_sum == int.from_bytes(rom[0x14E:0x150], "big"),
    }


def inspect(path: Path) -> dict:
    before = path.stat()
    source = path.read_bytes()
    if len(source) > 16 * 1024 * 1024:
        raise ValueError(f"Archive exceeds the bounded inventory size: {path}")
    result = {
        "path": str(path.resolve()),
        "size": len(source),
        "sha256": sha256(source),
        "members": [],
    }
    with zipfile.ZipFile(io.BytesIO(source)) as archive:
        entries = archive.infolist()
        if len(entries) > 128 or sum(e.file_size for e in entries) > 32 * 1024 * 1024:
            raise ValueError(f"Archive exceeds the bounded member census: {path}")
        result["zip_comment_hex"] = archive.comment.hex()
        result["zip_integrity_valid"] = True
        for index, entry in enumerate(entries):
            # ZipFile.read validates the decompressed member CRC and length.
            contents = archive.read(entry)
            member = {
                "index": index,
                "name": entry.filename,
                "is_directory": entry.is_dir(),
                "uncompressed_size": entry.file_size,
                "compressed_size": entry.compress_size,
                "compression_method": entry.compress_type,
                "local_header_offset": entry.header_offset,
                "stored_crc32": f"{entry.CRC:08x}",
                "computed_crc32": f"{zlib.crc32(contents) & 0xFFFFFFFF:08x}",
                "sha256": sha256(contents),
                "sha1": hashlib.sha1(contents).hexdigest(),
            }
            if not entry.is_dir() and Path(entry.filename).suffix.lower() in (".gb", ".gbc"):
                member["game_boy_header"] = header(contents)
                member["banks_16k"] = [
                    {
                        "index": offset // 16384,
                        "offset": offset,
                        "size": len(contents[offset:offset + 16384]),
                        "sha256": sha256(contents[offset:offset + 16384]),
                        "distinct_byte_count": len(set(contents[offset:offset + 16384])),
                    }
                    for offset in range(0, len(contents), 16384)
                ]
            result["members"].append(member)
    after = path.stat()
    result["source_unchanged"] = (
        before.st_size == after.st_size
        and before.st_mtime_ns == after.st_mtime_ns
        and sha256(path.read_bytes()) == result["sha256"]
    )
    if not result["source_unchanged"]:
        raise ValueError(f"Source changed during inventory: {path}")
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("sources", nargs="*", type=Path)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-inventory/inventory.json")
    args = parser.parse_args()
    sources = args.sources or [Path.home() / "Downloads" / name for name in DEFAULT_NAMES]
    archives = [inspect(path) for path in sources]
    archive_groups: dict[str, list[str]] = {}
    rom_groups: dict[str, dict] = {}
    for archive in archives:
        archive_groups.setdefault(archive["sha256"], []).append(archive["path"])
        for member in archive["members"]:
            if "game_boy_header" not in member:
                continue
            group = rom_groups.setdefault(member["sha256"], {
                "sha256": member["sha256"],
                "sha1": member["sha1"],
                "size": member["uncompressed_size"],
                "header": member["game_boy_header"],
                "sources": [],
            })
            group["sources"].append({"archive": archive["path"], "member": member["name"]})
    report = {
        "schema_version": 1,
        "header_reference": "https://github.com/gbdev/pandocs/blob/master/src/The_Cartridge_Header.md",
        "archive_count": len(archives),
        "unique_archive_count": len(archive_groups),
        "rom_member_count": sum(len(group["sources"]) for group in rom_groups.values()),
        "unique_rom_count": len(rom_groups),
        "all_sources_unchanged": all(archive["source_unchanged"] for archive in archives),
        "archive_duplicate_groups": [
            {"sha256": sha, "paths": paths} for sha, paths in archive_groups.items() if len(paths) > 1
        ],
        "roms": list(rom_groups.values()),
        "archives": archives,
    }
    destination = args.output.resolve()
    if destination in {source.resolve() for source in sources}:
        raise ValueError("Inventory output must not overwrite an input archive")
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({key: report[key] for key in (
        "archive_count", "unique_archive_count", "rom_member_count", "unique_rom_count",
        "all_sources_unchanged",
    )}, indent=2))
    for rom in report["roms"]:
        h = rom["header"]
        print(f"{h['title_11']} / {h['manufacturer_code']}: {rom['size']} bytes, {h['mapper']}, SHA256 {rom['sha256']}")
    print(destination)


if __name__ == "__main__":
    main()

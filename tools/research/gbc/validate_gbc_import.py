"""Verify every published GBC cartridge byte against its source ZIP, independently of the application.

Each Game Boy Color build holds one cartridge ROM and nothing else; its source ZIP is the build's
media in the shared media root. This reads both with the standard library and checks that the ROM
is exactly the ZIP's single .gbc member, that the ZIP still passes its own CRCs, and that the
cartridge header parses and agrees with the ROM. Nothing is imported, moved or written to the corpus.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path
import zipfile

from inventory_gbc_sources import ROOT, header

sys.path.insert(0, str(ROOT / "tools" / "common"))
from sample_paths import SAMPLE_BUILDS, gbc_rom  # noqa: E402


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--media", type=Path, default=ROOT.parent / "Media",
                    help="shared media root holding each build's source ZIP")
    ap.add_argument("--output", type=Path, help="directory to write validation.json into")
    args = ap.parse_args()

    builds = sorted(d for d in SAMPLE_BUILDS.iterdir() if d.is_dir() and ", GBC - " in d.name)
    if not builds:
        raise SystemExit("no GBC builds are staged")

    cartridges = []
    for build in builds:
        rom_path = gbc_rom(build.name)
        rom = rom_path.read_bytes()
        files = [p for p in build.rglob("*") if p.is_file()]
        if files != [rom_path]:
            raise SystemExit(f"{build.name}: a build holds its cartridge and nothing else; found {len(files)} files")

        media = args.media / build.name
        zips = sorted(p for p in media.iterdir() if p.is_file() and p.suffix.lower() == ".zip")
        if len(zips) != 1:
            raise SystemExit(f"{build.name}: expected one source ZIP in {media}, found {len(zips)}")
        with zipfile.ZipFile(zips[0]) as archive:
            if archive.testzip() is not None:
                raise SystemExit(f"{zips[0].name}: a member failed its stored CRC")
            members = [m for m in archive.infolist() if m.filename.lower().endswith(".gbc")]
            if len(members) != 1:
                raise SystemExit(f"{zips[0].name}: expected one .gbc member, found {len(members)}")
            member = members[0]
            member_bytes = archive.read(member)

        if rom != member_bytes:
            raise SystemExit(f"{build.name}: the staged ROM differs from its ZIP member")
        if rom_path.name != member.filename:
            raise SystemExit(f"{build.name}: the ROM is renamed; expected {member.filename!r}, found {rom_path.name!r}")
        fields = header(rom)
        for check in ("nintendo_logo_matches", "rom_size_matches", "header_checksum_matches", "global_checksum_matches"):
            if not fields.get(check):
                raise SystemExit(f"{build.name}: cartridge header check {check} failed")

        cartridges.append({"build": build.name, "rom": rom_path.name, "romBytes": len(rom), "romSha256": digest(rom),
                           "sourceZip": zips[0].name, "sourceZipSha256": digest(zips[0].read_bytes()),
                           "memberCrc32": f"{member.CRC:08x}", "header": fields})

    report = {"schemaVersion": 2, "passed": True, "cartridges": cartridges}
    if args.output:
        args.output.mkdir(parents=True, exist_ok=True)
        (args.output / "validation.json").write_text(json.dumps(report, indent=2, default=str), encoding="utf-8")
    print(json.dumps({"passed": True, "cartridges": len(cartridges),
                      "builds": [c["build"] for c in cartridges]}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

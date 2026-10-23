"""Read-only census of imported THDJ, THP8, and THPG J2ME packages.

Run from the repository root:
    python tools/research/mobile-later-j2me/resource_census.py

Reads original.jar directly, validates ZIP CRCs and package SHA-256, and emits
JSON to stdout. Does not extract files or execute any Java/game code.
"""

import argparse
import collections
import hashlib
import json
import pathlib
import re
import struct
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


TITLES = ("thdj-j2me", "thp8-j2me", "thpg-j2me")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def identify(data):
    if len(data) >= 33 and data.startswith(b"\x89PNG\r\n\x1a\n") and data[12:16] == b"IHDR":
        return "png"
    if len(data) >= 14 and data.startswith(b"MThd\0\0\0\6"):
        return "midi"
    if len(data) >= 8 and data.startswith(b"MMMD") and struct.unpack_from(">I", data, 4)[0] == len(data) - 8:
        return "smaf"
    if len(data) >= 26 and data.startswith(b"BM"):
        return "bmp"
    if data.startswith(b"#!AMR\n"):
        return "amr"
    if data.startswith(b"MB\5\0"):
        return "mbac-v5"
    if data.startswith(b"MT\5\0"):
        return "mtra-v5"
    if data.startswith(b"\xca\xfe\xba\xbe"):
        return "java-class"
    return "other" if data else "empty"


def read_bundle(data):
    require(len(data) >= 5, "truncated bundle")
    require(struct.unpack_from(">I", data)[0] == len(data) - 4, "outer length")
    count = data[4]
    base = 5 + 10 * count
    require(count > 0 and base <= len(data), "entry count")
    entries = []
    seen = set()
    previous_end = 0
    for number in range(count):
        rid, kind, offset, length = struct.unpack_from(">BBII", data, 5 + number * 10)
        require(rid not in seen, "duplicate resource id")
        require(kind in (0, 2, 3, 6), "unverified resource type")
        require(offset == previous_end and base + offset + length <= len(data), "payload bounds/continuity")
        payload = data[base + offset:base + offset + length]
        entries.append({"id": rid, "type": kind, "offset": base + offset,
                        "length": length, "format": identify(payload)})
        seen.add(rid)
        previous_end = offset + length
    require(base + previous_end == len(data), "trailing bytes")
    return entries


def inspect_strings(data, language_file):
    def read_utf(position):
        require(position + 2 <= len(data), "truncated string length")
        length = struct.unpack_from(">H", data, position)[0]
        end = position + 2 + length
        require(end <= len(data), "truncated string")
        return data[position + 2:end], end

    position = 0
    strings = 0
    if language_file:
        while position < len(data):
            _, position = read_utf(position)
            strings += 1
    else:
        require(len(data) >= 4, "truncated string directory")
        count = struct.unpack_from(">I", data)[0]
        require(0 < count <= len(data) // 6, "string directory count")
        position = 4
        offsets = []
        for _ in range(count):
            _, position = read_utf(position)
            require(position + 4 <= len(data), "truncated language offset")
            offsets.append(struct.unpack_from(">I", data, position)[0])
            position += 4
        for offset in offsets:
            require(offset == position and offset + 8 <= len(data), "language offset")
            count, _ = struct.unpack_from(">II", data, offset)
            position += 8
            require(count <= (len(data) - position) // 6, "string count")
            ids = set()
            for _ in range(count):
                require(position + 4 <= len(data), "truncated string id")
                rid = struct.unpack_from(">I", data, position)[0]
                require(rid not in ids, "duplicate string id")
                ids.add(rid)
                _, position = read_utf(position + 4)
                strings += 1
    require(position == len(data), "trailing string table bytes")
    return strings


def inspect_variant(builds, variant):
    archive_path = package_in(builds / variant["outputPath"], builds_root=builds)
    actual_hash = hashlib.sha256(archive_path.read_bytes()).hexdigest()
    require(actual_hash == variant["sha256"], "package hash mismatch")
    files = collections.Counter()
    extensions = collections.Counter()
    resources = collections.Counter()
    types = collections.Counter()
    bundles = []
    string_tables = []
    membership = {}
    with zipfile.ZipFile(archive_path) as archive:
        contents = {item.filename: archive.read(item) for item in archive.infolist() if not item.is_dir()}
        for name, data in contents.items():
            files[identify(data)] += 1
            extensions[pathlib.PurePosixPath(name).suffix or "(none)"] += 1
            if name.endswith(".lang") or re.fullmatch(r"sr(?:_[a-z]+)?\.ini", name):
                string_tables.append({"name": name, "strings": inspect_strings(data, name.endswith(".lang"))})
            if re.fullmatch(r"res(?:[2-9][0-9]*)?\.raw", name):
                entries = read_bundle(data)
                bundle_number = 1 if name == "res.raw" else int(name[3:-4])
                for entry in entries:
                    require(entry["id"] not in membership, "duplicate cross-bundle resource id")
                    membership[entry["id"]] = bundle_number
                    resources[entry["format"]] += 1
                    types[str(entry["type"])] += 1
                bundles.append({"name": name, "sha256": hashlib.sha256(data).hexdigest(),
                                "length": len(data), "entries": len(entries)})
        external = []
        if "table.raw" in contents:
            data = contents["table.raw"]
            require(len(data) >= 4 and struct.unpack_from(">I", data)[0] == len(data) - 4 and len(data) % 2 == 0,
                    "invalid table length")
            pairs = list(zip(data[4::2], data[5::2]))
            require(len(dict(pairs)) == len(pairs), "duplicate table resource id")
            for rid, number in pairs:
                if number == 0:
                    name = f"_{rid:02X}.mid"
                    require(name in contents and identify(contents[name]) == "midi", "missing external MIDI")
                    external.append(name)
                else:
                    require(membership.get(rid) == number, "table bundle membership mismatch")
            for rid, number in membership.items():
                require(dict(pairs).get(rid, 1) == number, "unmapped resource outside default bundle")
        return {"title": variant["title"]["id"], "sha256": actual_hash, "outputPath": variant["outputPath"],
                "family": "downhill-loose" if not bundles else "infospace-split" if "table.raw" in contents else "infospace-monolithic",
                "looseFormats": dict(sorted(files.items())), "extensions": dict(sorted(extensions.items())),
                "bundledFormats": dict(sorted(resources.items())), "resourceTypes": dict(sorted(types.items())),
                "bundles": bundles, "stringTables": string_tables, "externalMidi": external,
                "wrapper": "WRAPPER.class" in contents,
                "mascotApiClasses": sum(b"com/mascotcapsule/micro3d/v3/" in data
                                        for name, data in contents.items() if name.endswith(".class"))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path, default=pathlib.Path("Sample/Builds/mobile-catalog.json"))
    args = parser.parse_args()
    catalog = json.loads(args.catalog.read_text(encoding="utf-8"))
    variants = [variant for variant in catalog["variants"] if
                (variant.get("title") or {}).get("id") in TITLES and variant["status"] == "imported"]
    reports = [inspect_variant(args.catalog.parent, variant) for variant in variants]
    totals = {}
    for title in TITLES:
        selected = [report for report in reports if report["title"] == title]
        total = {"packages": len(selected), "families": dict(collections.Counter(report["family"] for report in selected)),
                 "bundles": sum(len(report["bundles"]) for report in selected),
                 "wrapperPackages": sum(report["wrapper"] for report in selected),
                 "externalMidi": sum(len(report["externalMidi"]) for report in selected)}
        total["stringTables"] = sum(len(report["stringTables"]) for report in selected)
        for key in ("looseFormats", "extensions", "bundledFormats", "resourceTypes"):
            counter = collections.Counter()
            for report in selected:
                counter.update(report[key])
            total[key] = dict(sorted(counter.items()))
        totals[title] = total
    print(json.dumps({"totals": totals, "variants": reports}, indent=2))


if __name__ == "__main__":
    main()

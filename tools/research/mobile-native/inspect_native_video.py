#!/usr/bin/env python3
"""Inventory supplied native media and static executable evidence. Never runs games.

Writes only the optional JSON report. Reads E32 metadata and the complete gzip
LXCE payloads carried by four N-Gage launchers; inventories all DTRZ members and
all Zodiac THSL/PRC resources. Pillow is used only to count GIF image frames.
"""

import argparse
import hashlib
import io
import json
import re
import struct
import zlib
from pathlib import Path

import inspect_native as native
import inspect_zodiac_native as zodiac


def sha(data):
    return hashlib.sha256(data).hexdigest()


def u32(data, at):
    return struct.unpack_from("<I", data, at)[0]


def strings(data):
    for encoding, pattern in (("ascii", rb"[ -~]{5,}"), ("utf-16le", rb"(?:[ -~]\x00){5,}")):
        for match in re.finditer(pattern, data):
            yield {"offset": match.start(), "encoding": encoding, "text": match.group().decode(encoding)}


def media_hits(data):
    pattern = r"video|movie|mpeg|theora|\.avi|\.3gp|\.rec|replay|\.gif|intro|splash|playback|flic|bink|codec|vorbis"
    return [s for s in strings(data) if re.search(pattern, s["text"], re.I)]


def signatures(data):
    found = []
    for name, signature in (("AVI RIFF type", b"AVI "), ("ISO media ftyp", b"ftyp"),
                            ("MPEG sequence", b"\x00\x00\x01\xb3"),
                            ("MPEG program stream", b"\x00\x00\x01\xba"),
                            ("Theora identification", b"\x80theora"),
                            ("Matroska EBML", b"\x1a\x45\xdf\xa3"),
                            ("QuickTime movie atom", b"moov")):
        starts = [m.start() for m in re.finditer(re.escape(signature), data)]
        if starts:
            found.append({"candidate": name, "offsets": starts})
    return found  # Candidates alone are not a format identification.


def c_string(data, at, end):
    assert 0 <= at < end <= len(data)
    stop = data.index(0, at, end)
    return data[at:stop].decode("ascii")


def read_lxce(data):
    assert data[:4] == b"LXCE" and u32(data, 4) == 1
    image_base = u32(data, 8)
    segments, at = [], 0x38
    for name, address_field, size_field in (("code", 0x10, 0x14), ("data", 0x20, 0x24),
                                           ("imports", 0x28, 0x2C), ("relocations", 0x30, 0x34)):
        size = u32(data, size_field)
        assert at + size <= len(data)
        segments.append({"name": name, "offset": at, "size": size, "virtual_address": u32(data, address_field)})
        at += size
    assert at == len(data)
    imports = segments[2]

    def map_import(rva, count=1):
        at = rva + image_base - imports["virtual_address"] + imports["offset"]
        assert imports["offset"] <= at <= imports["offset"] + imports["size"] - count
        return at

    rows = []
    for at in range(imports["offset"], imports["offset"] + imports["size"] - 19, 20):
        lookup, timestamp, chain, name_rva, address_table = struct.unpack_from("<5I", data, at)
        if (lookup, timestamp, chain, name_rva, address_table) == (0, 0, 0, 0, 0):
            break
        name = c_string(data, map_import(name_rva), imports["offset"] + imports["size"])
        ordinals = []
        for index in range(4096):
            value = u32(data, map_import(lookup + index * 4, 4))
            if not value:
                break
            assert value & 0x80000000
            ordinals.append(value & 0x7FFFFFFF)
        else:
            raise ValueError("Unterminated LXCE import lookup")
        rows.append({"descriptor_offset": at, "name": name, "ordinals": ordinals})
    else:
        raise ValueError("Unterminated LXCE import directory")
    return {"image_base": image_base, "entry_address": u32(data, 0xC), "segments": segments, "imports": rows}


def e32(data):
    result = {"file_bytes": len(data), "file_sha256": sha(data)}
    if data[16:20] != b"EPOC":
        return result
    result["e32"] = True
    def imports_from_e32():
        count, base = u32(data, 0x54), u32(data, 0x6C)
        size, at, rows = u32(data, base), base + 4, []
        assert 0 < size <= len(data) - base and count < 4096
        for _ in range(count):
            name_offset, number = struct.unpack_from("<II", data, at)
            assert number < 4096 and at + 8 + number * 4 <= base + size
            rows.append({"descriptor_offset": at,
                         "name": c_string(data, base + name_offset, base + size),
                         "ordinals": list(struct.unpack_from(f"<{number}I", data, at + 8))})
            at += 8 + number * 4
        return rows

    offset = u32(data, len(data) - 4)
    if offset < len(data) - 20 and data[offset:offset + 3] == b"\x1f\x8b\x08":
        result["launcher_imports"] = imports_from_e32()
        decoder = zlib.decompressobj(31)
        decoded = decoder.decompress(data[offset:-4], 16 * 1024 * 1024)
        assert decoder.eof and not decoder.unused_data and not decoder.unconsumed_tail
        result["gzip"] = {"offset": offset, "encoded_bytes": len(data) - offset - 4,
                          "decoded_bytes": len(decoded), "sha256": sha(decoded)}
        result["lxce"] = read_lxce(decoded)
    else:
        decoded = data
        count, base = u32(data, 0x54), u32(data, 0x6C)
        code_end = u32(data, 0x64) + u32(data, 0x30)
        if base >= len(data) or code_end > len(data):
            result["incomplete_e32"] = {"declared_code_end": code_end, "declared_import_offset": base,
                                        "declared_dll_count": count}
        else:
            result["imports"] = imports_from_e32()
    result["media_strings"] = media_hits(decoded)
    result["signature_candidates"] = signatures(decoded)
    return result


def zodiac_replays(arm):
    """The exact corpus's legacy controller streams, through the native terminator.

    The native reader receives +0x4c, checks the prefix, then advances two bytes
    before reading its first event. Records here all use the legacy prefix 4.
    This inventories authored bytes; it does not run a replay or infer tick rate.
    """
    assert sha(arm) == "d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7"
    starts = [u32(arm, 0x9481C + index * 4) for index in range(21)]
    records, aggregate = [], hashlib.sha256()
    for index, start in enumerate(starts):
        limit = min([len(arm), start + 65536] + [p for p in starts if p > start])
        assert struct.unpack_from("<H", arm, start + 0x4C)[0] == 4
        at, events = start + 0x4E, []
        while at + 2 <= limit:
            value = struct.unpack_from("<H", arm, at)[0]
            at += 2
            if value & 0xFF00 == 0xFF00:
                break
            events.append(value)
        else:
            raise ValueError("Unterminated native replay")
        data = arm[start:at]
        aggregate.update(data)
        records.append({"index": index, "offset": start, "bytes_through_terminator": len(data),
                        "sha256": sha(data), "settings_prefix": list(data[:5]),
                        "event_offset": start + 0x4E, "event_count": len(events),
                        "terminator": value, "event_words": events})
    return {"pointer_table": 0x9481C, "records": records,
            "source_bytes": sum(r["bytes_through_terminator"] for r in records),
            "aggregate_sha256": aggregate.hexdigest()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    catalog = json.loads(args.catalog.read_text(encoding="utf-8"))
    result = {}
    for title in ("thps-ngage", "thps4-zodiac"):
        variant = next(v for v in catalog["variants"] if v.get("title", {}).get("id") == title and v["status"] == "imported")
        directory = args.catalog.parent / variant["outputPath"] / "Contents"
        inventory = [{"name": p.relative_to(directory).as_posix(), "bytes": p.stat().st_size, "sha256": sha(p.read_bytes())}
                     for p in sorted(directory.rglob("*")) if p.is_file()]
        record = {"package_sha256": variant["sha256"], "files": inventory}
        if title == "thps-ngage":
            archive = next(directory.rglob("game_data.dz"))
            record["archive"] = native.inspect_dtrz(archive, True)
            raw = archive.read_bytes()
            for entry in record["archive"]["entries"]:
                payload = zlib.decompress(raw[entry["deflate_offset"]:entry["offset"] + entry["encoded_size"]], -15)
                entry["signature_candidates"] = signatures(payload)
                if entry["name"].lower().endswith(".gif"):
                    from PIL import Image
                    picture = Image.open(io.BytesIO(payload))
                    entry["gif"] = {"size": list(picture.size), "frames": picture.n_frames}
                if entry["name"].lower().endswith(".rec"):
                    entry["replay_header_words_at_0x200"] = list(struct.unpack_from("<11I", payload, 0x200))
                    entry["replay_settings_at_0x22c"] = list(struct.unpack_from("<5h", payload, 0x22C))
            record["native_images"] = [{"name": p.relative_to(directory).as_posix(), **e32(p.read_bytes())}
                                       for p in sorted(directory.rglob("*"))
                                       if p.is_file() and p.suffix.lower() in (".exe", ".app", ".dll")]
        else:
            record["archive"] = native.inspect_zodiac(next(directory.rglob("THSL.dat")), True)
            prc = next(directory.rglob("*.prc")).read_bytes()
            arm, _, _ = zodiac.arm_resource(prc)
            record["arm_media_strings"] = media_hits(arm)
            record["arm_signature_candidates"] = signatures(arm)
            record["authored_input_replays"] = zodiac_replays(arm)
            for resource in record["archive"]["prc"]["resources"]:
                data = prc[resource["offset"]:resource["offset"] + resource["size"]]
                if resource["type"] == "ARMZ":
                    data = arm
                resource["decoded_sha256"] = sha(data)
                resource["media_strings"] = media_hits(data)
                resource["signature_candidates"] = signatures(data)
            for entry in record["archive"]["entries"]:
                raw = next(directory.rglob("THSL.dat")).read_bytes()
                payload = raw[entry["offset"]:entry["offset"] + entry["size"]]
                if entry["name"].lower().endswith(".lvc"):
                    payload, _ = zodiac.lvc.decode_lvc(payload)
                    entry["lvc_decoded_bytes"] = len(payload)
                    entry["lvc_decoded_sha256"] = sha(payload)
                entry["signature_candidates"] = signatures(payload)
        result[title] = record
    text = json.dumps(result, indent=2)
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(text, encoding="utf-8")
    else:
        print(text)


if __name__ == "__main__":
    main()

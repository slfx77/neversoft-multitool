#!/usr/bin/env python3
"""Read-only corpus inspection for N-Gage THPS and Zodiac THPS4.

Reads packages already imported by SampleGenerator. Does not extract files or
execute game applications. Uses only Python's standard library. --entries adds
all member offsets, lengths and decoded/preserved SHA-256 hashes to JSON stdout.
"""

import argparse
import collections
import hashlib
import json
import pathlib
import struct
import zlib


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def summarize(entries, include_entries):
    result = {
        "entry_count": len(entries),
        "payload_bytes": sum(entry["size"] for entry in entries),
        "extensions": dict(sorted(collections.Counter(
            pathlib.PurePosixPath(entry["name"]).suffix.lower() for entry in entries).items())),
    }
    if include_entries:
        result["entries"] = entries
    return result


def inspect_dtrz(path, include_entries):
    data = path.read_bytes()
    assert data[:4] == b"DTRZ" and data[8] == 0
    file_count, directory_count = struct.unpack_from("<HH", data, 4)
    position = 9
    names, directories = [], [""]
    for output, count in ((names, file_count), (directories, directory_count - 1)):
        for _ in range(count):
            end = data.index(0, position)
            output.append(data[position:end].decode("ascii"))
            position = end + 1
    attributes_offset = position
    attributes = [struct.unpack_from("<HHH", data, position + i * 6) for i in range(file_count)]
    position += file_count * 6
    assert struct.unpack_from("<HH", data, position) == (1, file_count)
    position += 4
    locations_offset = position
    locations = [struct.unpack_from("<IIII", data, position + i * 16) for i in range(file_count)]
    assert locations[0][0] == position + file_count * 16
    entries = []
    aggregate = hashlib.sha256()
    for i, (offset, size, second_size, method) in enumerate(locations):
        directory, index, flags = attributes[i]
        assert index == i and flags == 0xffff and directory < directory_count
        assert size == second_size and method == 8
        end = locations[i + 1][0] if i + 1 < file_count else len(data)
        assert end > offset + 10
        assert data[offset:offset + 10] == bytes.fromhex("1f8b080000000000000b")
        decoder = zlib.decompressobj(-15)
        payload = decoder.decompress(data[offset + 10:end], size + 1)
        assert decoder.eof and len(payload) == size
        assert not decoder.unused_data and not decoder.unconsumed_tail
        aggregate.update(payload)
        name = "/".join(part for part in (directories[directory], names[i]) if part).replace("\\", "/")
        entries.append({"name": name, "offset": offset, "encoded_size": end - offset,
                        "deflate_offset": offset + 10, "size": size,
                        "sha256": sha256(payload), "header_hex": payload[:32].hex()})
    result = {"path": str(path), "sha256": sha256(data), "bytes": len(data),
              "directory_count": directory_count, "attributes_offset": attributes_offset,
              "locations_offset": locations_offset, "data_offset": locations[0][0],
              "concatenated_payload_sha256": aggregate.hexdigest(),
              "all_members_have_no_gzip_trailer": True, **summarize(entries, include_entries)}
    music = []
    for sibling in sorted(path.parent.glob("*.dat")):
        audio = sibling.read_bytes()
        if audio[:4] != b"OggS":
            continue
        segments = audio[26]
        first_packet = 27 + segments
        assert audio[first_packet:first_packet + 7] == b"\x01vorbis"
        music.append({"name": sibling.name, "bytes": len(audio), "sha256": sha256(audio),
                      "channels": audio[first_packet + 11],
                      "sample_rate": struct.unpack_from("<I", audio, first_packet + 12)[0]})
    result["external_ogg_tracks"] = music
    executable = path.with_name("tonyhawk.exe").read_bytes()
    result["executable"] = {"sha256": sha256(executable), "bytes": len(executable),
                            "signature_at_0x10": executable[16:20].decode("ascii")}
    return result


def inspect_zodiac(path, include_entries):
    data = path.read_bytes()
    count = struct.unpack_from("<I", data)[0]
    assert count == 33
    prefix = b"\\PALM\\PROGRAMS\\TonyHawk-THSL\\"
    next_offset = 4 + count * 76
    entries = []
    for i in range(count):
        path_bytes, path_word, offset, size = struct.unpack_from("<64sIII", data, 4 + i * 76)
        name, padding = path_bytes.split(b"\0", 1)
        assert name.startswith(prefix) and not any(padding)
        assert offset == next_offset and offset + size <= len(data)
        payload = data[offset:offset + size]
        # This equality is an observed relation across the current sample only.
        upper = name.upper()
        upper += b"\0" * (-len(upper) % 4)
        folded = 0x00666600
        for word, in struct.iter_unpack("<I", upper):
            folded ^= word
        assert folded == path_word
        record = {"name": name[len(prefix):].decode("ascii"), "offset": offset,
                  "size": size, "path_word": f"0x{path_word:08x}",
                  "sha256": sha256(payload), "header_hex": payload[:32].hex()}
        if record["name"].endswith(".vag"):
            assert payload[:4] == b"KVAG"
            encoded_size, sample_rate, stereo_flag = struct.unpack_from("<IIH", payload, 4)
            assert encoded_size + 14 == size
            record["kvag"] = {"encoded_size": encoded_size, "sample_rate": sample_rate,
                              "stereo_flag": stereo_flag}
        if record["name"].endswith(".lvc"):
            assert payload[0] == 0x70
            record["lvc_length_candidate"] = int.from_bytes(payload[1:4], "little")
        entries.append(record)
        next_offset = offset + size
    assert next_offset == len(data)
    prc_path = path.parent.parent / "Tony Hawk 4.prc"
    prc = prc_path.read_bytes()
    resource_count = struct.unpack_from(">H", prc, 76)[0]
    resources = []
    for i in range(resource_count):
        kind, resource_id, offset = struct.unpack_from(">4sHI", prc, 78 + i * 10)
        end = struct.unpack_from(">I", prc, 78 + (i + 1) * 10 + 6)[0] if i + 1 < resource_count else len(prc)
        assert 78 + resource_count * 10 <= offset < end <= len(prc)
        resource = {"type": kind.decode("ascii"), "id": resource_id,
                    "offset": offset, "size": end - offset,
                    "header_hex": prc[offset:min(end, offset + 24)].hex()}
        if kind == b"ARMZ":
            arm = zlib.decompress(prc[offset:end], 31)
            resource["gzip_payload_bytes"] = len(arm)
            resource["gzip_payload_sha256"] = sha256(arm)
        resources.append(resource)
    return {"path": str(path), "sha256": sha256(data), "bytes": len(data),
            "all_payload_ranges_contiguous_to_eof": True, **summarize(entries, include_entries),
            "prc": {"path": str(prc_path), "sha256": sha256(prc), "bytes": len(prc),
                    "name": prc[:32].split(b"\0", 1)[0].decode("ascii"),
                    "type": prc[60:64].decode("ascii"), "creator": prc[64:68].decode("ascii"),
                    "resources": resources}}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path,
                        default=pathlib.Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--entries", action="store_true")
    args = parser.parse_args()
    catalog = json.loads(args.catalog.read_text(encoding="utf-8"))
    results = {}
    for variant in catalog["variants"]:
        title_id = (variant.get("title") or {}).get("id")
        if title_id not in ("thps-ngage", "thps4-zodiac") or variant["status"] != "imported":
            continue
        contents = args.catalog.parent / variant["outputPath"] / "Contents"
        if title_id == "thps-ngage":
            result = inspect_dtrz(next(contents.rglob("game_data.dz")), args.entries)
        else:
            result = inspect_zodiac(next(contents.rglob("THSL.dat")), args.entries)
        result["package_sha256"] = variant["sha256"]
        results[title_id] = result
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    main()

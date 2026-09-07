#!/usr/bin/env python3
"""Validate Zodiac LVC streams and report decoded structures; never execute game code."""

import argparse
import collections
import hashlib
import json
import pathlib
import struct
import zlib


def decode_lvc(source):
    """Independent reference implementation of ARMZ decoder 0xC44..0x1238."""
    if len(source) < 4 or source[0] != 0x70:
        raise ValueError("Missing LVC header")
    size = int.from_bytes(source[1:4], "little")
    if not size:
        raise ValueError("Empty LVC payload")
    position = 4
    output = bytearray()
    opcodes = collections.Counter()

    def read(count):
        nonlocal position
        if position + count > len(source):
            raise ValueError(f"Truncated operands at {position:#x}")
        value = source[position:position + count]
        position += count
        return value

    while len(output) < size:
        opcode = read(1)[0]
        opcodes[opcode] += 1
        if opcode < 0x80:
            output += read(opcode)
        elif opcode <= 0x82:
            count = int.from_bytes(read(2), "big")
            width = 1 << (opcode - 0x80)
            output += read(width) * count
        elif opcode in (0x83, 0x84):
            count = read(1)[0]
            width = 2 if opcode == 0x83 else 4
            value = int.from_bytes(read(width), "little")
            step = int.from_bytes(read(2), "little", signed=True)
            for _ in range(count):
                output += value.to_bytes(width, "little")
                value = (value + step) & ((1 << (width * 8)) - 1)
        else:
            distance = int.from_bytes(read(2), "little")
            if not 0 < distance <= len(output):
                raise ValueError(f"Invalid backward distance {distance}")
            for _ in range(opcode & 0x7f):
                output.append(output[-distance])
        if len(output) > size:
            raise ValueError(f"Output overrun: {len(output)} > {size}")
    if position != len(source):
        raise ValueError(f"Trailing input: {len(source) - position} bytes")
    return bytes(output), opcodes


def zodiac_contents(catalog_path):
    catalog = json.loads(catalog_path.read_text(encoding="utf-8"))
    variant = next(v for v in catalog["variants"]
                   if (v.get("title") or {}).get("id") == "thps4-zodiac" and v["status"] == "imported")
    return catalog_path.parent / variant["outputPath"] / "Contents"


def lvc_members(contents):
    archive = next(contents.rglob("THSL.dat")).read_bytes()
    for i in range(struct.unpack_from("<I", archive)[0]):
        name, _, offset, size = struct.unpack_from("<64sIII", archive, 4 + i * 76)
        name = name.split(b"\0")[0].rsplit(b"\\")[-1].decode("ascii")
        if name.endswith(".lvc"):
            yield name, offset, archive[offset:offset + size]


def decode_gba_lz(source):
    if len(source) < 4 or source[0] != 0x10:
        raise ValueError("Missing nested BIOS LZ77 header")
    size = int.from_bytes(source[1:4], "little")
    position = 4
    output = bytearray()
    while len(output) < size:
        flags = source[position]
        position += 1
        for bit in range(7, -1, -1):
            if len(output) == size:
                break
            if flags & (1 << bit):
                first, second = source[position:position + 2]
                position += 2
                distance = ((first & 15) << 8) + second + 1
                for _ in range((first >> 4) + 3):
                    output.append(output[-distance])
            else:
                output.append(source[position])
                position += 1
    if len(output) != size:
        raise ValueError("Nested BIOS LZ77 output overrun")
    return bytes(output), position


def model_bank_summary(data, gba_rom=None):
    count = struct.unpack_from("<I", data)[0] // 4
    offsets = list(struct.unpack_from("<" + "I" * count, data))
    result = []
    for i, start in enumerate(offsets):
        end = offsets[i + 1] if i + 1 < count else len(data)
        encoded = data[start:end]
        model, used = decode_gba_lz(encoded) if encoded[0] == 0x10 else (encoded, len(encoded))
        assert len(encoded) - used <= 3 and not any(encoded[used:])
        words = struct.unpack_from("<19I", model)
        assert model[:4] == b"S3D\x06"
        record = {"index": i, "offset": start, "bytes": end - start,
                       "nested_lz77": encoded[0] == 0x10, "decoded_bytes": len(model),
                       "sha256": hashlib.sha256(model).hexdigest(),
                       "frame_stride": words[1], "tick_count": words[2], "clip_count": words[3],
                       "vertex_counts": list(model[16:20]), "face_counts": list(model[20:24]),
                       "remap_offset": words[6], "clip_table_offset": words[7],
                       "face_bank_offset": words[8], "pose_offset": words[9],
                       "remap_closes": words[6] + 2 * words[2] == words[7],
                       "clip_table_closes": (words[7] + words[3] * 4 + 3) & ~3 == len(model),
                       "pose_frames": (words[6] - words[9]) // words[1] if words[1] else None}
        if gba_rom is not None:
            pointer, compressed = struct.unpack_from("<II", gba_rom, 0xc198c + i * 8)
            gba_source = gba_rom[pointer - 0x08000000:]
            if compressed:
                gba_model, _ = decode_gba_lz(gba_source)
            else:
                gba_words = struct.unpack_from("<19I", gba_source)
                gba_model = gba_source[:(gba_words[7] + gba_words[3] * 4 + 3) & ~3]
            record["byte_identical_to_gba"] = model == gba_model
            record["gba_model_pointer"] = pointer
        result.append(record)
    return result


def texture_bank_summary(data, gba_rom=None):
    name_width = struct.unpack_from("<I", data)[0]
    stride = name_width + 4
    first_payload = struct.unpack_from("<I", data, 4 + name_width)[0]
    assert (first_payload - 4) % stride == 0
    count = (first_payload - 4) // stride
    names, offsets = [], []
    for i in range(count):
        at = 4 + i * stride
        name = data[at:at + name_width].split(b"\0")[0].decode("ascii")
        offset = struct.unpack_from("<I", data, at + name_width)[0]
        names.append(name)
        offsets.append(offset)
    assert names[-1] == "LAST_LABEL" and offsets[-1] == len(data)
    assert all(left < right for left, right in zip(offsets, offsets[1:]))
    codecs = collections.Counter()
    identical = 0
    for i in range(0, count - 1, 2):
        assert names[i].replace("_pal_start", "_comp_bin_start") == names[i + 1]
        encoded = data[offsets[i + 1]:offsets[i + 2]]
        codecs[(encoded[0], int.from_bytes(encoded[1:4], "little"))] += 1
        if gba_rom is not None and gba_rom.find(data[offsets[i]:offsets[i + 2]]) >= 0:
            identical += 1
    return {"name_width": name_width, "records_including_sentinel": count,
            "palette_art_pairs": (count - 1) // 2, "data_offset": first_payload,
            "codecs": [{"type": f"{kind:02x}", "decoded_bytes": size, "count": n}
                       for (kind, size), n in sorted(codecs.items())],
            "complete_pairs_found_byte_identical_in_gba": identical if gba_rom is not None else None}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path,
                        default=pathlib.Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--disassemble-codec", action="store_true",
                        help="Use optional installed capstone to print static ARM decoder instructions.")
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    if args.disassemble_codec:
        import capstone
        prc = next(contents.rglob("*.prc")).read_bytes()
        arm = zlib.decompress(prc[0x138a:0xb5756], 31)
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
        for instruction in decoder.disasm(arm[0xc44:0x1238], 0xc44):
            print(f"{instruction.address:08x} {instruction.mnemonic} {instruction.op_str}")
        return

    digest = hashlib.sha256()
    total = 0
    all_opcodes = collections.Counter()
    records = []
    gba_path = next(args.catalog.parent.glob("*Pro Skater 4*GBA*/*.gba"), None)
    gba_rom = gba_path.read_bytes() if gba_path else None
    for name, offset, compressed in lvc_members(contents):
        data, opcodes = decode_lvc(compressed)
        all_opcodes.update(opcodes)
        digest.update(data)
        total += len(data)
        record = {"name": name, "archive_offset": offset, "compressed_bytes": len(compressed),
                  "decoded_bytes": len(data), "sha256": hashlib.sha256(data).hexdigest(),
                  "header_hex": data[:48].hex(),
                  "opcode_counts": {f"{op:02x}": n for op, n in sorted(opcodes.items())}}
        if name == "modldata.lvc":
            record["models"] = model_bank_summary(data, gba_rom)
        if name == "textures.lvc":
            record["textures"] = texture_bank_summary(data, gba_rom)
        records.append(record)
    print(json.dumps({"members": records, "decoded_total": total,
                      "comparison_gba_rom_sha256": hashlib.sha256(gba_rom).hexdigest() if gba_rom else None,
                      "aggregate_sha256": digest.hexdigest(),
                      "opcode_counts": {f"{op:02x}": n for op, n in sorted(all_opcodes.items())}}, indent=2))


if __name__ == "__main__":
    main()

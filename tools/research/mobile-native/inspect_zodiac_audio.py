"""Inspect addressed Zodiac effect streams; never execute the application.

The ARM bank loader at 0x5c6ec rebases 53 table words. Playback at 0x721cc
reads KVAG fields and uses (declared_size - 14) encoded bytes from header+14.
The two first directory slots intentionally reference the same stored stream.
"""
import argparse
import hashlib
import json
import pathlib
import struct
import sys
import zlib

sys.dont_write_bytecode = True
import inspect_audio as audio
import inspect_zodiac_lvc as lvc


def inspect(data, pcm=False):
    first = struct.unpack_from("<I", data)[0]
    assert first % 4 == 0 and 8 <= first < len(data)
    offsets = struct.unpack_from("<" + "I" * (first // 4), data)
    assert list(offsets) == sorted(offsets)
    distinct = list(dict.fromkeys(offsets))
    entries = []
    for index, offset in enumerate(distinct):
        end = distinct[index + 1] if index + 1 < len(distinct) else len(data)
        magic, declared, rate, stereo = struct.unpack_from("<4sIIH", data, offset)
        assert magic == b"KVAG" and declared > 14 and rate > 0 and stereo in (0, 1)
        assert offset + declared <= end
        payload = data[offset + 14:offset + declared]
        entry = {"offset": offset, "slots": [i for i, value in enumerate(offsets) if value == offset],
                 "declaredSize": declared, "sampleRate": rate, "channels": stereo + 1,
                 "runtimeEncodedBytes": len(payload),
                 "unplayedFollowingBytes": end - offset - declared,
                 "storedCarrierSha256": hashlib.sha256(data[offset:offset + 14 + declared]).hexdigest()}
        if pcm:
            # Reframe only in memory for the independent standard decoder. This
            # reproduces the source-established playback window, not a repair.
            carrier = b"KVAG" + struct.pack("<IIH", len(payload), rate, stereo) + payload
            entry.update(audio.decode(carrier, "kvag"))
        entries.append(entry)
    return {"decodedSha256": hashlib.sha256(data).hexdigest(), "decodedBytes": len(data),
            "slots": list(offsets), "entries": entries}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pcm", action="store_true", help="Reference-decode the runtime windows through FFmpeg")
    parser.add_argument("--disassemble", action="store_true", help="Include relevant static ARM instructions using optional capstone")
    parser.add_argument("--catalog", type=pathlib.Path, default=pathlib.Path("Sample/Builds/mobile-catalog.json"))
    args = parser.parse_args()
    contents = lvc.zodiac_contents(args.catalog)
    _, _, encoded = next(row for row in lvc.lvc_members(contents) if row[0] == "sndefx.lvc")
    data, _ = lvc.decode_lvc(encoded)
    result = inspect(data, args.pcm)
    if args.disassemble:
        import capstone
        application = next(contents.rglob("*.prc")).read_bytes()
        arm = zlib.decompress(application[0x138a:0xb5756], 31)
        result["armSha256"] = hashlib.sha256(arm).hexdigest()
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
        result["armInstructions"] = [f"{ins.address:08X} {ins.mnemonic} {ins.op_str}"
            for start, end in [(0x5c6ec, 0x5c808), (0x721cc, 0x722b0), (0x72538, 0x725ac),
                               (0x730f0, 0x73428), (0x73428, 0x73680), (0x73680, 0x73800)]
            for ins in decoder.disasm(arm[start:end], start)]
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

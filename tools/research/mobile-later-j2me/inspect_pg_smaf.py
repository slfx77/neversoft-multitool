"""Independent original-JAR census of Proving Ground's five SMAF scores.

Only reads data. Yamaha SMAF 3.05 sections 4.1/4.4 and 9.2 describe
the chunk lengths, score header and CRC. Event/voice rendering is separate.
"""
import argparse
import binascii
import hashlib
import json
from pathlib import Path
import struct
import zipfile

from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402

PACKAGE = "7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1"
SPEC = "https://img.atwiki.jp/mmfuta/attach/19/78/SMAF3.05.pdf"


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def chunks(raw, begin, end):
    result = []
    while begin < end:
        assert begin + 8 <= end
        size = struct.unpack_from(">I", raw, begin + 4)[0]
        assert size <= end - begin - 8
        result.append(dict(idHex=raw[begin:begin + 4].hex(), offset=begin,
                           size=size, data=raw[begin + 8:begin + 8 + size].hex()))
        begin += 8 + size
    assert begin == end
    return result


def inspect(raw):
    assert raw[:4] == b"MMMD" and struct.unpack_from(">I", raw, 4)[0] == len(raw) - 8
    crc = binascii.crc_hqx(raw[:-2], 0xffff) ^ 0xffff
    assert crc == int.from_bytes(raw[-2:], "big")
    top = chunks(raw, 8, len(raw) - 2)
    tracks = []
    for item in top:
        kind = bytes.fromhex(item["idHex"])
        if kind[:3] != b"MTR":
            assert kind == b"CNTI", "Uninterpreted non-score SMAF chunk"
            continue
        body = bytes.fromhex(item["data"])
        assert len(body) >= 6 and body[0] == 0, "Expected Handy Phone Standard score"
        subchunks = chunks(raw, item["offset"] + 8 + 6, item["offset"] + 8 + item["size"])
        assert len({c["idHex"] for c in subchunks}) == len(subchunks)
        setup = []
        for subchunk in subchunks:
            tag = bytes.fromhex(subchunk["idHex"])
            assert tag in (b"MspI", b"Mtsu", b"Mtsq"), "Uninterpreted score chunk"
            if tag == b"Mtsu":
                data = bytes.fromhex(subchunk["data"])
                pos = 0
                while pos < len(data):
                    assert data[pos:pos + 2] == b"\xff\xf0" and pos + 3 <= len(data)
                    size = data[pos + 2]
                    assert size > 0 and pos + 3 + size <= len(data) and data[pos + 2 + size] == 0xf7
                    setup.append(dict(offset=subchunk["offset"] + 8 + pos,
                                      data=data[pos + 3:pos + 3 + size].hex()))
                    pos += 3 + size
        sequence = next(c for c in subchunks if c["idHex"] == b"Mtsq".hex())
        assert body[1:4] == bytes([0, 2, 2]), "This census expects stream sequences with 4 ms timebases"
        events = sequence_events(bytes.fromhex(sequence["data"]), sequence["offset"] + 8)
        seek = bytes.fromhex(next(c["data"] for c in subchunks if c["idHex"] == b"MspI".hex()))
        assert seek[:3] == b"st:" and seek[7:11] == b",sp:" and seek[15:] == b"," and len(seek) == 16
        start, stop = int.from_bytes(seek[3:7], "big"), int.from_bytes(seek[11:15], "big")
        assert start == 0 and stop == sequence["size"] - 4
        tracks.append(dict(number=kind[3], format=body[0], sequenceType=body[1],
                           durationTimebase=body[2], gateTimebase=body[3],
                           channelStatus=body[4:6].hex(), chunks=subchunks, setup=setup,
                           startOffset=start, stopOffset=stop, events=events))
    return dict(bytes=len(raw), sha256=sha(raw), crc=crc, chunks=top, tracks=tracks)


def sequence_events(raw, base):
    """Strict Handy Phone grammar; retain all event bytes and source order."""
    at = milliseconds = 0
    events = []

    def byte():
        nonlocal at
        assert at < len(raw), "Truncated sequence"
        value = raw[at]
        at += 1
        return value

    def duration():
        first = byte()
        if first < 128:
            return first
        second = byte()
        assert second < 128
        return ((first & 127) << 7 | second) + 128

    while at < len(raw):
        start = at
        if raw[at:at + 4] == bytes(4):
            assert at + 4 == len(raw)
            events.append(dict(offset=base + at, order=len(events), kind="end", milliseconds=milliseconds,
                               data=raw[at:].hex()))
            return events
        delta = duration()
        milliseconds += delta * 4
        opcode = byte()
        extra = {}
        if opcode == 255:
            code = byte()
            if code == 0:
                kind = "nop"
            else:
                assert code == 240, "Uninterpreted exclusive opcode"
                size = byte()
                assert size > 0 and at + size <= len(raw) and raw[at + size - 1] == 247
                extra["exclusive"] = raw[at:at + size].hex()
                at += size
                kind = "exclusive"
        elif opcode == 0:
            code = byte()
            cls, value = code >> 4 & 3, code & 15
            extra["channel"] = code >> 6
            if cls == 3:
                kind = {0: "program", 1: "bank", 2: "octave_shift", 3: "modulation",
                        4: "pitch_bend", 7: "volume", 10: "pan", 11: "expression"}[value]
                extra["value"] = byte()
            else:
                kind = ["expression_short", "pitch_bend_short", "modulation_short"][cls]
                assert 1 <= value <= 14, "Reserved shortened controller value"
                extra["value"] = value
        else:
            note, octave, channel = opcode & 15, opcode >> 4 & 3, opcode >> 6
            assert 1 <= note <= 12
            gate = duration()
            assert gate > 0
            kind = "note"
            extra = dict(channel=channel, octave=octave, note=note, gate=gate,
                         unshiftedMidiNote=36 + octave * 12 + note, gateEndMilliseconds=milliseconds + 4 * gate)
        events.append(dict(offset=base + start, order=len(events), kind=kind, delta=delta,
                           milliseconds=milliseconds, data=raw[start:at].hex(), **extra))
    raise AssertionError("Missing authored EOS")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", default="output/mobile-pg-smaf.json")
    parser.add_argument("--extract", help="Optional scratch directory for the five original scores")
    args = parser.parse_args()
    builds = Path("Sample/Builds")
    variant = next(v for v in json.loads((builds / "mobile-catalog.json").read_text())["variants"]
                   if v["sha256"] == PACKAGE and v["status"] == "imported")
    path = package_in(builds / variant["outputPath"])
    assert sha(path.read_bytes()) == PACKAGE
    streams = []
    with zipfile.ZipFile(path) as jar:
        assert jar.testzip() is None
        raw = jar.read("res5.raw")
        for entry in read_bundle(raw):
            if entry["type"] != 6:
                continue
            payload = raw[entry["offset"]:entry["offset"] + entry["length"]]
            result = dict(resource=entry, **inspect(payload))
            streams.append(result)
            if args.extract:
                output = Path(args.extract).resolve()
                assert not output.is_relative_to(builds.resolve()), "Scratch extraction must be outside originals"
                output.mkdir(parents=True, exist_ok=True)
                (output / f"resource_{entry['id']:03}.mmf").write_bytes(payload)
    assert len(streams) == 5
    Path(args.output).write_text(json.dumps(dict(package=PACKAGE, member="res5.raw", specification=SPEC,
                                               streams=streams), indent=2), encoding="utf-8")
    print(f"{len(streams)} CRC-exact SMAF streams; {sum(len(s['tracks']) for s in streams)} Handy Phone score tracks; "
          f"{sum(len(t['setup']) for s in streams for t in s['tracks'])} original setup events; no graphics/PCM chunks")
    from collections import Counter
    print(Counter(e["kind"] for s in streams for t in s["tracks"] for e in t["events"]))


if __name__ == "__main__":
    main()

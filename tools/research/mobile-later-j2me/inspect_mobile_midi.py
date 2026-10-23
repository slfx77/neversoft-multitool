"""Read-only original-package SMF event and exact timing census; no game executes.

Uses the original MMA Standard MIDI Files 1.0 specification. Retains every
event payload and unknown chunk, and reports malformed files separately.
Timing fractions are seconds, with source track/order retained at equal ticks.
"""
import argparse
from collections import Counter
from fractions import Fraction
import hashlib
import io
import json
from pathlib import Path
import re
import struct
import sys
import zipfile

from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def vlq(raw, position):
    value = 0
    for _ in range(4):
        require(position < len(raw), "truncated variable-length quantity")
        octet = raw[position]
        position += 1
        value = value * 128 + (octet & 127)
        if octet < 128:
            return value, position
    raise ValueError("variable-length quantity exceeds four bytes")


def track_events(raw, track):
    position, tick, running = 0, 0, None
    events = []
    ended = False
    while position < len(raw):
        offset = position
        delta, position = vlq(raw, position)
        tick += delta
        require(position < len(raw), "missing event status")
        status = raw[position]
        omitted = status < 128
        if omitted:
            require(running is not None, "running status without prior channel status")
            status = running
        else:
            position += 1
        event = dict(track=track, order=len(events), offset=offset, delta=delta,
                     tick=tick, status=status, runningStatus=omitted)
        if 0x80 <= status <= 0xef:
            running = status
            length = 1 if status >> 4 in (12, 13) else 2
            require(position + length <= len(raw), "truncated channel event")
            data = raw[position:position + length]
            require(all(value < 128 for value in data), "channel data has status bit")
            position += length
            event.update(kind="channel", channel=status & 15, message=status >> 4,
                         data=data.hex())
        elif status in (0xf0, 0xf7, 0xff):
            running = None
            if status == 0xff:
                require(position < len(raw) and raw[position] < 128, "invalid meta-event type")
                event["meta"] = raw[position]
                position += 1
            length, position = vlq(raw, position)
            require(position + length <= len(raw), "truncated meta/SysEx payload")
            data = raw[position:position + length]
            position += length
            event.update(kind="meta" if status == 0xff else "sysex", data=data.hex())
            if event.get("meta") == 0x2f:
                require(length == 0, "nonempty end-of-track event")
                require(position == len(raw), "end-of-track is not the last event")
                ended = True
            if event.get("meta") == 0x51:
                require(length >= 3, "short tempo event")
                tempo = int.from_bytes(data[:3], "big")
                require(tempo > 0, "zero tempo")
                event["tempo"] = tempo
        else:
            raise ValueError(f"status {status:02x} is not an SMF channel/meta/SysEx event")
        event["encodedLength"] = position - offset
        events.append(event)
    require(ended, "track lacks end-of-track event")
    return events


def seconds_pair(value):
    return [value.numerator, value.denominator]


def parse(raw):
    require(len(raw) >= 14 and raw[:4] == b"MThd", "missing SMF header")
    size = int.from_bytes(raw[4:8], "big")
    require(size >= 6 and 8 + size <= len(raw), "invalid SMF header bounds")
    form, count, division = struct.unpack_from(">HHH", raw, 8)
    require(form in (0, 1, 2) and count > 0 and (form != 0 or count == 1), "invalid format/track count")
    if division & 0x8000:
        fps_code = (division >> 8) - 256
        require(fps_code in (-24, -25, -29, -30) and division & 255, "invalid SMPTE division")
        fps = Fraction(30000, 1001) if fps_code == -29 else Fraction(-fps_code)
        step = 1 / (fps * (division & 255))
    else:
        require(division > 0, "zero PPQN")
        step = None
    position = 8 + size
    tracks, alien = [], []
    while position < len(raw):
        require(position + 8 <= len(raw), "truncated chunk header")
        kind = raw[position:position + 4]
        length = int.from_bytes(raw[position + 4:position + 8], "big")
        start = position + 8
        require(start + length <= len(raw), "truncated chunk payload")
        data = raw[start:start + length]
        if kind == b"MTrk":
            tracks.append(track_events(data, len(tracks)))
        else:
            alien.append(dict(id=kind.hex(), offset=position, length=length, sha256=sha(data)))
        position = start + length
    require(len(tracks) == count, "declared track count mismatch")
    warnings = []
    if form == 1 and any("tempo" in event for track in tracks[1:] for event in track):
        warnings.append("Format-1 tempo outside conductor track; timeline merges source track/order deterministically.")
    timelines = tracks if form == 2 else [sorted((e for t in tracks for e in t),
                                               key=lambda e: (e["tick"], e["track"], e["order"]))]
    durations = []
    for timeline in timelines:
        tick, elapsed, tempo = 0, Fraction(0), 500000
        for event in timeline:
            elapsed += (event["tick"] - tick) * (step if step is not None else Fraction(tempo, division * 1000000))
            event["seconds"] = seconds_pair(elapsed)
            tick = event["tick"]
            if "tempo" in event:
                tempo = event["tempo"]
        durations.append(seconds_pair(elapsed))
    events = [event for track in tracks for event in track]
    return dict(format=form, trackCount=count, division=division,
                headerExtension=raw[14:8 + size].hex(), alienChunks=alien,
                eventCount=len(events), runningStatusEvents=sum(e["runningStatus"] for e in events),
                channelMessages=dict(sorted(Counter(f'{e["message"]:x}' for e in events if e["kind"] == "channel").items())),
                controllers=dict(sorted(Counter(str(bytes.fromhex(e["data"])[0]) for e in events
                                                if e.get("message") == 11).items())),
                metaTypes=dict(sorted(Counter(f'{e["meta"]:02x}' for e in events if "meta" in e).items())),
                sysExPayloads=sorted({e["data"] for e in events if e["kind"] == "sysex"}),
                durationsSeconds=durations, warnings=warnings, tracks=tracks)


def compare_mido(raw, smf):
    """Independent library checks every event byte/delta plus merged timing."""
    import mido
    midi = mido.MidiFile(file=io.BytesIO(raw))
    require((midi.type, len(midi.tracks), midi.ticks_per_beat) ==
            (smf["format"], smf["trackCount"], smf["division"]), "Mido header differs")
    for expected, actual in zip(smf["tracks"], midi.tracks):
        require(len(expected) == len(actual), "Mido event count differs")
        for event, message in zip(expected, actual):
            require(event["delta"] == message.time, "Mido event delta differs")
            encoded = bytes(message.bytes())
            require(encoded[0] == event["status"], "Mido event status differs")
            if event["kind"] == "channel":
                require(encoded[1:].hex() == event["data"], "Mido channel payload differs")
            elif event["kind"] == "meta":
                require(encoded[1] == event["meta"], "Mido meta type differs")
                length, position = vlq(encoded, 2)
                require(encoded[position:].hex() == event["data"] and len(encoded) - position == length,
                        "Mido meta payload differs")
    expected = sorted((e for track in smf["tracks"] for e in track if e["kind"] == "channel"),
                      key=lambda e: (e["tick"], e["track"], e["order"]))
    elapsed, index, maximum_error = 0.0, 0, 0.0
    for message in midi:
        elapsed += message.time
        if not message.is_meta:
            event = expected[index]
            require(bytes(message.bytes()).hex() == f'{event["status"]:02x}' + event["data"],
                    "Mido merged channel order differs")
            exact = event["seconds"][0] / event["seconds"][1]
            maximum_error = max(maximum_error, abs(elapsed - exact))
            index += 1
    require(index == len(expected) and maximum_error < 1e-9, "Mido merged timeline differs")
    exact_duration = smf["durationsSeconds"][0]
    require(abs(midi.length - exact_duration[0] / exact_duration[1]) < 1e-9, "Mido duration differs")
    return dict(channelEvents=index, maximumSecondsError=maximum_error)


def event_digest(smf):
    digest = hashlib.sha256()
    for track in smf["tracks"]:
        digest.update(struct.pack("<i", len(track)))
        for event in track:
            payload = bytes.fromhex(event["data"])
            digest.update(struct.pack("<iiqqiii?iqq", event["track"], event["order"], event["delta"],
                                      event["tick"], event["offset"], event["encodedLength"],
                                      event["status"], event["runningStatus"], event.get("meta", -1),
                                      *event["seconds"]))
            digest.update(struct.pack("<i", len(payload)))
            digest.update(payload)
    return digest.hexdigest()


def census(catalog_path, verify_mido=False):
    catalog = json.loads(catalog_path.read_text(encoding="utf-8"))
    variants = [v for v in catalog["variants"] if v["status"] == "imported"
                and v["title"]["platform"] == "J2ME"]
    unique = {}

    def add(raw, variant, member):
        digest = sha(raw)
        if digest not in unique:
            result = dict(sha256=digest, bytes=len(raw), locations=[])
            try:
                result["smf"] = parse(raw)
                if verify_mido:
                    result["mido"] = compare_mido(raw, result["smf"])
            except ValueError as ex:
                result["error"] = str(ex)
            unique[digest] = result
        unique[digest]["locations"].append(dict(title=variant["title"]["id"], package=variant["sha256"], member=member))

    for variant in variants:
        root = catalog_path.parent / variant["outputPath"]
        original = package_in(root, builds_root=catalog_path.parent).read_bytes()
        require(sha(original) == variant["sha256"], "original package hash mismatch")
        with zipfile.ZipFile(package_in(root, builds_root=catalog_path.parent)) as archive:
            entries = {info.filename: archive.read(info) for info in archive.infolist() if not info.is_dir()}
        for name, raw in entries.items():
            if raw.startswith(b"MThd"):
                add(raw, variant, name)
            elif re.fullmatch(r"res(?:[2-9][0-9]*)?\.raw", name):
                for entry in read_bundle(raw):
                    data = raw[entry["offset"]:entry["offset"] + entry["length"]]
                    if data.startswith(b"MThd"):
                        add(data, variant, f'{name}#id={entry["id"]}@{entry["offset"]}')
        if variant["title"]["id"] == "thaw-j2me":
            sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "mobile-jamdat"))
            from resolve_thaw_graph import resolved
            # The existing independent resolver reads adjacent source class/bundle
            # members. Require all imported contents to equal the original ZIP first.
            for name, raw in entries.items():
                require((root / "Contents" / name).read_bytes() == raw, "imported THAW source differs from original ZIP")
            _, readers = resolved(root / "Contents" / "game.0", return_readers=True)
            for member, reader in readers.items():
                for node in reader.nodes:
                    if node["type"] == 12 and node["data"].startswith(b"MThd"):
                        add(node["data"], variant, f'graph:{member}/node:{node["index"]}@{node["offset"]}')
    results = sorted(unique.values(), key=lambda item: item["sha256"])
    messages = Counter()
    controllers = Counter()
    for result in results:
        if "smf" in result:
            messages.update(result["smf"]["channelMessages"])
            controllers.update(result["smf"]["controllers"])
    return dict(packages=len(variants), uniqueStreams=len(results),
                locations=sum(len(item["locations"]) for item in results),
                valid=sum("smf" in item for item in results),
                channelMessages=dict(sorted(messages.items())), controllers=dict(sorted(controllers.items())),
                streams=results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path("Sample/Builds/mobile-catalog.json"))
    parser.add_argument("--output", type=Path)
    parser.add_argument("--golden", type=Path)
    parser.add_argument("--mido", type=Path, help="Isolated Mido installation directory for independent cross-check")
    args = parser.parse_args()
    if args.mido:
        sys.path.insert(0, str(args.mido.resolve()))
    result = census(args.catalog, args.mido is not None)
    if args.golden:
        require(all("error" not in item for item in result["streams"]), "Cannot pin failed reference streams")
        golden = []
        for stream in result["streams"]:
            smf = stream["smf"]
            golden.append(dict(sha256=stream["sha256"], bytes=stream["bytes"], locations=stream["locations"],
                               format=smf["format"], trackCount=smf["trackCount"], division=smf["division"],
                               eventCount=smf["eventCount"], durationsSeconds=smf["durationsSeconds"],
                               eventDigest=event_digest(smf)))
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(golden, indent=2), encoding="utf-8")
    encoded = json.dumps(result, indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(encoded, encoding="utf-8")
        print(json.dumps({key: value for key, value in result.items() if key != "streams"}, indent=2))
        for stream in result["streams"]:
            if "error" in stream:
                print(stream["sha256"], stream["error"], stream["locations"])
    else:
        print(encoded)

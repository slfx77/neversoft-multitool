"""Independent rational OTA timeline and NumPy preview reference; no game execution.

Musical fields: Nokia Smart Messaging 3.0 section 3.6.
Preview policy: 22050 Hz sine, amplitude 12000*volume/15, natural 7/8 gate,
staccato half gate, continuous full gate, phase reset and 44-sample linear ramps.
This policy is a portable preview, not an assertion of handset timbre.
"""
import argparse
from fractions import Fraction
import hashlib
import json
from pathlib import Path
import re
import sys
import wave
import zipfile

from inspect_ott import inspect
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mobile-jamdat"))
from inspect_gamemidlet_media import inspect as inspect_embedded
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mobile-later-j2me"))
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402

RATE = 22050
TEMPOS = [25, 28, 31, 35, 40, 45, 50, 56, 63, 70, 80, 90, 100, 112, 125, 140,
          160, 180, 200, 225, 250, 285, 320, 355, 400, 450, 500, 565, 635, 715, 800, 900]


def timeline(song):
    state = dict(scale=1, style=0, tempo=63, volume=7)
    notes, definitions = [], {}
    time = Fraction(0)
    for pattern in song["patterns"]:
        assert pattern["repeats"] < 15
        if pattern["instructions"]:
            definitions[pattern["id"]] = pattern["instructions"]
        for _ in range(pattern["repeats"] + 1):
            for instruction in definitions[pattern["id"]]:
                op = instruction["op"]
                if op != "note":
                    state[op] = TEMPOS[instruction["value"]] if op == "tempo" else instruction["value"]
                    continue
                duration = Fraction(240, state["tempo"] * (1 << instruction["duration"]))
                duration *= [Fraction(1), Fraction(3, 2), Fraction(7, 4), Fraction(2, 3)][instruction["modifier"]]
                start = int(time * RATE + Fraction(1, 2))
                time += duration
                end = int(time * RATE + Fraction(1, 2))
                count = end - start
                gate = [Fraction(7, 8), Fraction(1), Fraction(1, 2)][state["style"]]
                audible = int(count * gate) if instruction["note"] and state["volume"] else 0
                notes.append(dict(pitch=instruction["note"], **state,
                                  startFrame=start, frameCount=count, audibleFrames=audible))
    return dict(frameCount=int(time * RATE + Fraction(1, 2)), notes=notes)


def synthesize(item):
    import numpy as np
    pcm = np.zeros(item["frameCount"], dtype="<i2")
    for note in item["notes"]:
        size = note["audibleFrames"]
        if not size:
            continue
        frequency = 440 * 2 ** (note["scale"] + (note["pitch"] - 10) / 12)
        indices = np.arange(size, dtype=np.float64)
        ramp = min(RATE // 500, size // 2)
        envelope = np.minimum(1, np.minimum(indices, size - 1 - indices) / ramp) if ramp else 1
        pcm[note["startFrame"]:note["startFrame"] + size] = np.rint(
            12000 * note["volume"] / 15 * envelope * np.sin(indices * (2 * np.pi * frequency / RATE))).astype("<i2")
    return pcm


def collect():
    root = Path("Sample/Builds")
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    result = {}

    def add(data, source):
        sha = hashlib.sha256(data).hexdigest()
        if sha not in result:
            song = inspect(data)
            result[sha] = dict(sourceSha256=sha, bytes=len(data), sources=[], song=song, **timeline(song))
        result[sha]["sources"].append(source)
        return sha

    originals = {}
    for variant in catalog["variants"]:
        if variant["status"] != "imported" or variant["title"]["platform"] != "J2ME":
            continue
        directory = root / variant["outputPath"] / "Contents"
        for path in directory.rglob("*.ott"):
            data = path.read_bytes()
            sha = add(data, dict(path=path.relative_to(root).as_posix()))
            originals[sha] = data
        if variant["sha256"] == "2d467bf3d7dde56ea862cf356239ec20bc462ad2fcbe0031166a35465634e297":
            for tone in inspect_embedded(directory)["embeddedTones"]:
                data = bytes.fromhex(tone["hex"])
                sha = add(data, dict(path=Path(tone["source"]).relative_to(root).as_posix(),
                                    classSha256=tone["sourceSha256"], field=tone["field"],
                                    classFileOffset=tone["classFileOffset"], bytecodeOffset=tone["bytecodeOffset"]))
                originals[sha] = data
        if variant["title"]["id"] in ("thp8-j2me", "thpg-j2me"):
            path = package_in(root / variant["outputPath"])
            assert hashlib.sha256(path.read_bytes()).hexdigest() == variant["sha256"]
            with zipfile.ZipFile(path) as archive:
                for name in archive.namelist():
                    if not re.fullmatch(r"res(?:[0-9]+)?\.raw", name):
                        continue
                    bundle = archive.read(name)
                    for entry in read_bundle(bundle):
                        if entry["type"] != 2:
                            continue
                        data = bundle[entry["offset"]:entry["offset"] + entry["length"]]
                        sha = add(data, dict(path=path.relative_to(root).as_posix(), packageSha256=variant["sha256"],
                                            bundle=name, bundleSha256=hashlib.sha256(bundle).hexdigest(),
                                            resourceId=entry["id"], offset=entry["offset"]))
                        originals[sha] = data
    return sorted(result.values(), key=lambda item: item["sourceSha256"]), originals


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--materialize", type=Path)
    parser.add_argument("--compare-wav", type=Path)
    args = parser.parse_args()
    items, originals = collect()
    if args.materialize:
        args.materialize.mkdir(parents=True, exist_ok=True)
        for sha, data in originals.items():
            (args.materialize / (sha + ".ott")).write_bytes(data)
    if args.compare_wav:
        import numpy as np
        for item in items:
            path = args.compare_wav / (item["sourceSha256"] + ".wav")
            with wave.open(str(path)) as wav:
                assert (wav.getnchannels(), wav.getsampwidth(), wav.getframerate(), wav.getnframes()) == (1, 2, RATE, item["frameCount"])
                pcm = np.frombuffer(wav.readframes(wav.getnframes()), dtype="<i2")
            expected = synthesize(item)
            delta = np.abs(pcm.astype(np.int32) - expected.astype(np.int32))
            assert delta.max(initial=0) <= 1, (path, delta.max())
            item["pcmComparison"] = dict(maxSampleDifference=int(delta.max(initial=0)),
                                         differentSamples=int(np.count_nonzero(delta)),
                                         pcmSha256=hashlib.sha256(pcm.tobytes()).hexdigest())
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(items, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(distinctTones=len(items), sourceLocations=sum(len(item["sources"]) for item in items),
                         noteEvents=sum(len(item["notes"]) for item in items),
                         sampleFrames=sum(item["frameCount"] for item in items))))


if __name__ == "__main__":
    main()

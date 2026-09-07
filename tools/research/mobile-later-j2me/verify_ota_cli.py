"""Verify real bundle extraction and OTA WAV export for all 12 supplied packages.

Runs only the multitool CLI, not Java or game applications. Independently checks
original bytes, resource naming, WAV frames and PCM against the tone reference.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import wave


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", type=Path, default=Path("output/mobile-wiring-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll"))
    parser.add_argument("--reference", type=Path, default=Path("output/mobile-ota-all-verified.json"))
    parser.add_argument("--output", type=Path, default=Path("TestOutput/mobile-infospace-ota-cli"))
    args = parser.parse_args()
    reference = json.loads(args.reference.read_text())
    groups = {}
    for item in reference:
        for source in item["sources"]:
            if "bundle" in source:
                groups.setdefault((source["path"], source["bundle"]), []).append((source, item))
    report = []
    args.output.mkdir(parents=True, exist_ok=True)
    for (source_path, bundle_name), tones in groups.items():
        original = Path("Sample/Builds") / source_path
        bundle = original.parent / "Contents" / bundle_name
        before = (digest(original), digest(bundle))
        source, _ = tones[0]
        assert before == (source["packageSha256"], source["bundleSha256"])
        target = args.output / source["packageSha256"][:12]
        target.mkdir(exist_ok=True)
        commands = [["archive", str(bundle), "-o", str(target / "extracted")],
                    ["audio", str(target / "extracted" / bundle.stem), "-o", str(target / "wav")]]
        for number, command in enumerate(commands):
            completed = subprocess.run(["dotnet", str(args.cli), *command], capture_output=True, text=True)
            (target / f"command-{number}.log").write_text(completed.stdout + completed.stderr, encoding="utf-8")
            assert completed.returncode == 0, (command, completed.stdout, completed.stderr)
        verified = []
        for source, item in tones:
            stem = f"resource_{source['resourceId']:03d}_type_02"
            tone = target / "extracted" / bundle.stem / (stem + ".ott")
            assert digest(tone) == item["sourceSha256"]
            with wave.open(str(target / "wav" / (stem + ".wav"))) as wav:
                assert (wav.getnchannels(), wav.getsampwidth(), wav.getframerate(), wav.getnframes()) == (1, 2, 22050, item["frameCount"])
                pcm = wav.readframes(wav.getnframes())
            assert hashlib.sha256(pcm).hexdigest() == item["pcmComparison"]["pcmSha256"]
            verified.append(dict(resourceId=source["resourceId"], sourceSha256=item["sourceSha256"],
                                 sampleFrames=item["frameCount"], pcmSha256=hashlib.sha256(pcm).hexdigest()))
        assert len(list((target / "wav").glob("*.wav"))) == len(tones)
        assert before == (digest(original), digest(bundle))
        report.append(dict(package=source["packageSha256"], bundle=bundle_name, tones=verified,
                           originalsUnchanged=True))
    assert len(report) == 12 and sum(len(item["tones"]) for item in report) == 69
    (args.output / "verification.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(packages=len(report), exportedTones=sum(len(item["tones"]) for item in report),
                         originalsUnchanged=True)))


if __name__ == "__main__":
    main()

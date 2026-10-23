"""Offline PCM reference for original SMFs using isolated FluidSynth/SoundFont.

The MIDI program is interpreted as musical events only. No original game or
application executes. Sources are preserved and outputs stay under TestOutput.
This diagnostic retains the CLI player's full release plus its extra stop grace;
render_mobile_midi_api.py is the canonical finite PCM reference for the tool.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import wave
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def read_source(stream, variants, builds):
    location = stream["locations"][0]
    directory = builds / variants[location["package"]]["outputPath"]
    original = package_in(directory)
    assert sha(original.read_bytes()) == location["package"]
    member = location["member"]
    with zipfile.ZipFile(original) as archive:
        if member.startswith("graph:"):
            sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "mobile-jamdat"))
            from resolve_thaw_graph import resolved
            for info in archive.infolist():
                if not info.is_dir():
                    assert archive.read(info) == (directory / "Contents" / info.filename).read_bytes()
            _, readers = resolved(directory / "Contents" / "game.0", return_readers=True)
            match = re.fullmatch(r"graph:(\d+)/node:(\d+)@(\d+)", member)
            node = readers[int(match[1])].nodes[int(match[2])]
            assert node["offset"] == int(match[3])
            raw = node["data"]
        elif "#id=" in member:
            name, position = member.split("#id=")
            offset = int(position.split("@")[1])
            raw = archive.read(name)[offset:offset + stream["bytes"]]
        else:
            raw = archive.read(member)
    assert sha(raw) == stream["sha256"] and len(raw) == stream["bytes"]
    return raw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--all", action="store_true")
    args = parser.parse_args()
    builds = Path("Sample/Builds")
    variants = {v["sha256"]: v for v in json.loads((builds / "mobile-catalog.json").read_text())["variants"]
                if v["status"] == "imported"}
    census = json.loads(Path("output/mobile-midi-events.json").read_text())
    tools = Path("output/research-tools/mobile-midi").resolve()
    provenance = json.loads((tools / "provenance.json").read_text())
    executable = tools / provenance["fluidSynth"]["executables"][0]
    font = tools / "GeneralUser-GS.sf2"
    assert sha(font.read_bytes()) == provenance["soundFont"]["sha256"]
    selected = census["streams"] if args.all else [s for s in census["streams"] if "d" in s["smf"]["channelMessages"]]
    output = Path("TestOutput/mobile-midi-reference").resolve()
    output.mkdir(parents=True, exist_ok=True)
    results = []
    for stream in selected:
        raw = read_source(stream, variants, builds)
        midi_path = output / (stream["sha256"] + ".mid")
        wav_path = output / (stream["sha256"] + ".wav")
        midi_path.write_bytes(raw)
        command = [str(executable), "-n", "-i", "-r", "22050", "-F", str(wav_path), "-T", "wav", "-O", "s16",
                   "-R", "0", "-C", "0", "-g", "0.2", "-o", "player.timing-source=sample",
                   "-o", "synth.cpu-cores=1", "-o", "synth.polyphony=1024", str(font), str(midi_path)]
        run = subprocess.run(command, capture_output=True, text=True, timeout=180)
        assert run.returncode == 0, (stream["sha256"], run.stdout, run.stderr)
        with wave.open(str(wav_path)) as wav:
            assert (wav.getnchannels(), wav.getsampwidth(), wav.getframerate()) == (2, 2, 22050)
            frames = wav.getnframes()
            pcm = wav.readframes(frames)
        assert len(pcm) == frames * 4 and any(pcm), "Missing PCM payload"
        duration = stream["smf"]["durationsSeconds"][0]
        event_end = duration[0] / duration[1]
        # FluidSynth's CLI waits for every active voice, then adds a two-second
        # stop grace. Long SoundFont envelopes can legitimately exceed 30s.
        assert event_end <= frames / 22050 <= event_end + 123, (stream["sha256"], "Unexpected renderer ending window")
        result = dict(sourceSha256=stream["sha256"], locations=stream["locations"],
                      eventDurationSeconds=duration, pcmFrames=frames, pcmSha256=sha(pcm),
                      rendererTailSeconds=frames / 22050 - event_end, stdout=run.stdout, stderr=run.stderr)
        results.append(result)
        (output / "reference.json").write_text(json.dumps(dict(toolchain=provenance, sampleRate=22050,
            gain=0.2, reverb=False, chorus=False, polyphony=1024, streams=results), indent=2), encoding="utf-8")
        assert sha(midi_path.read_bytes()) == stream["sha256"]
        print(stream["sha256"][:12], frames, "PCM frames; renderer tail", result["rendererTailSeconds"], flush=True)


if __name__ == "__main__":
    main()

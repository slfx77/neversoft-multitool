"""Independent FFmpeg PCM census for imported native/mobile music. No game execution."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess

DECODE_CACHE = {}


def decode(data, demuxer):
    key = (demuxer, hashlib.sha256(data).hexdigest())
    if key in DECODE_CACHE:
        return DECODE_CACHE[key]
    result = subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-xerror", "-f", demuxer,
                             "-i", "pipe:0", "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1"],
                            input=data, capture_output=True, check=True, timeout=120)
    DECODE_CACHE[key] = {"pcmBytes": len(result.stdout), "pcmSha256": hashlib.sha256(result.stdout).hexdigest()}
    return DECODE_CACHE[key]


def main():
    root = Path(__file__).resolve().parents[3] / "Sample" / "Builds"
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    result = {"kvag": [], "ogg": [], "amr": [], "mp3": []}
    for variant in catalog["variants"]:
        if variant["status"] != "imported":
            continue
        contents = root / variant["outputPath"] / "Contents"
        if variant["title"]["platform"] == "Zodiac":
            archive = next(contents.rglob("THSL.dat")).read_bytes()
            for i in range(struct.unpack_from("<I", archive)[0]):
                row = 4 + i * 76
                path = archive[row:row + 64].split(b"\0")[0].decode("ascii").split("\\")[-1]
                offset, length = struct.unpack_from("<II", archive, row + 68)
                data = archive[offset:offset + length]
                if data.startswith(b"KVAG"):
                    result["kvag"].append({"name": path, "sourceSha256": hashlib.sha256(data).hexdigest(), **decode(data, "kvag")})
        elif variant["title"]["platform"] == "N-Gage":
            for path in contents.rglob("*.dat"):
                data = path.read_bytes()
                if data.startswith(b"OggS"):
                    result["ogg"].append({"name": path.name, **decode(data, "ogg")})
        elif variant["title"]["platform"] == "J2ME":
            for path in contents.rglob("*.mp3"):
                data = path.read_bytes()
                digest = hashlib.sha256(data).hexdigest()
                # Independently measured ffprobe packet boundaries, not production
                # parser output. The source has a leading fragment and zero trailer.
                if digest == "f11a14fbca75bf27c1b15de4979d87870920c4209805efaf9448deb21de1b347":
                    start, end = 93, 237693
                    assert not any(data[end:]) and len(data[end:]) == 3974
                    reference = decode(data[start:end], "mp3")
                    original = subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-xerror",
                                               "-f", "mp3", "-i", "pipe:0", "-f", "s16le",
                                               "-acodec", "pcm_s16le", "pipe:1"],
                                              input=data, capture_output=True, timeout=120)
                    assert original.returncode != 0 and original.stderr
                    assert len(original.stdout) == reference["pcmBytes"]
                    assert hashlib.sha256(original.stdout).hexdigest() == reference["pcmSha256"]
                    reference = {**reference, "frameOffset": start, "frameLength": end - start,
                                 "trailingZeroBytes": len(data) - end,
                                 "originalStrictDecodeError": original.stderr.decode("utf-8", errors="replace").strip()}
                else:
                    reference = decode(data, "mp3")
                result["mp3"].append({"name": path.name, "sourceSha256": digest, **reference})
            for path in contents.rglob("*.amr"):
                data = path.read_bytes()
                result["amr"].append({"variant": variant["outputPath"], "name": path.name,
                                      "sourceSha256": hashlib.sha256(data).hexdigest(), **decode(data, "amr")})
    for channels in [1, 2]:
        data = b"KVAG" + struct.pack("<IIH", 256, 11025, channels - 1) + bytes(range(256))
        result[f"synthetic{channels}"] = decode(data, "kvag")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

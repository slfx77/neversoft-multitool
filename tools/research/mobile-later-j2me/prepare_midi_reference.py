"""Download isolated, pinned public MIDI reference tools into output/research-tools.

No system installation or project dependency is changed. The SoundFont is a
portable audition choice, not a claim about any original handset's timbre.
Provider licenses remain with the downloaded artifacts.
"""
import hashlib
import io
import json
from pathlib import Path
import urllib.request
import zipfile


def download(url, maximum=64 * 1024 * 1024):
    with urllib.request.urlopen(url, timeout=90) as response:
        raw = response.read(maximum + 1)
    if len(raw) > maximum:
        raise ValueError("Download exceeds the reference artifact bound")
    return raw


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def main():
    root = Path("output/research-tools/mobile-midi").resolve()
    root.mkdir(parents=True, exist_ok=True)
    url = "https://github.com/FluidSynth/fluidsynth/releases/download/v2.6.0/fluidsynth-v2.6.0-win10-x64-cpp11.zip"
    expected = "817262deacaa748edb3af6731dffe1766b00146790becfccc949a9f701e76681"
    archive = root / "fluidsynth-v2.6.0-win10-x64-cpp11.zip"
    raw = archive.read_bytes() if archive.exists() else download(url)
    if digest(raw) != expected:
        raise ValueError("FluidSynth release hash differs from the publisher's release-asset digest")
    archive.write_bytes(raw)
    extracted = root / "fluidsynth"
    extracted.mkdir(exist_ok=True)
    with zipfile.ZipFile(io.BytesIO(raw)) as source:
        for entry in source.infolist():
            destination = (extracted / entry.filename).resolve()
            if not destination.is_relative_to(extracted) or (entry.external_attr >> 16) & 0o170000 == 0o120000:
                raise ValueError("Unsafe reference archive path or symbolic link")
            if entry.is_dir():
                destination.mkdir(parents=True, exist_ok=True)
            else:
                destination.parent.mkdir(parents=True, exist_ok=True)
                destination.write_bytes(source.read(entry))
    # Keep the font and license on the same inspected immutable revision.
    commit = "684543d5e5efaef08d02be50dcda8d552478fa60"
    base = f"https://raw.githubusercontent.com/mrbumpy409/GeneralUser-GS/{commit}/"
    font_path = root / "GeneralUser-GS.sf2"
    font = font_path.read_bytes() if font_path.exists() else download(base + "GeneralUser-GS.sf2")
    blob = hashlib.sha1(f"blob {len(font)}\0".encode() + font).hexdigest()
    if blob != "298b552d2e9d1307e03e5c5c99d2c046aaed9ec3":
        raise ValueError("GeneralUser GS SoundFont differs from the inspected source blob")
    font_path.write_bytes(font)
    license_bytes = download(base + "documentation/LICENSE.txt")
    (root / "GeneralUser-GS-LICENSE.txt").write_bytes(license_bytes)
    report = dict(fluidSynth=dict(version="2.6.0", url=url, sha256=expected,
                                 executables=[str(path.relative_to(root)) for path in extracted.rglob("fluidsynth.exe")]),
                  soundFont=dict(name="GeneralUser GS 2.0.3", sourceCommit=commit,
                                 url=base + "GeneralUser-GS.sf2", sha256=digest(font),
                                 licenseUrl=base + "documentation/LICENSE.txt", licenseSha256=digest(license_bytes)),
                  policy="Reference artifacts only; no system installation, bundled dependency, or handset timbre claim.")
    (root / "provenance.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()

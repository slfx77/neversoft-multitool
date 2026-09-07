"""Create a synthetic JAR to exercise valid, unknown and wrong-size cartridge scanning."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    source = args.rom.read_bytes()
    assert len(source) in (1048576, 2097152)
    assert args.output.resolve() != args.rom.resolve()
    unknown = bytearray(source)
    unknown[-1] ^= 1
    entries = {"META-INF/MANIFEST.MF": b"Manifest-Version: 1.0\r\n\r\n",
               "verified/game.gbc": source, "unverified/game.gbc": bytes(unknown),
               "wrong-size/game.gbc": source[:-1]}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(args.output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for name, data in entries.items():
            archive.writestr(name, data)
    report = dict(kind="synthetic scanner fixture, not an original game package",
                  source=str(args.rom.resolve()), sourceSha256=hashlib.sha256(source).hexdigest(),
                  archiveSha256=hashlib.sha256(args.output.read_bytes()).hexdigest(),
                  expectedSupported=1, expectedUnsupported=2,
                  entries=[dict(path=name, bytes=len(data), sha256=hashlib.sha256(data).hexdigest())
                           for name, data in entries.items()])
    args.output.with_suffix(".json").write_text(json.dumps(report, indent=2)+"\n")
    assert args.rom.read_bytes() == source


if __name__ == "__main__":
    main()

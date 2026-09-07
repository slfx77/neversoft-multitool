"""Verify actual Windows Levels PNG artifacts against the independent ROM census."""
import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("golden", type=Path)
    args = parser.parse_args()
    report = json.loads((args.output / "ui-level-route-verification.json").read_text())
    reference = json.loads(args.golden.read_text())["levels"]
    assert sha(Path(report["input"]).read_bytes()) == report["inputHash"]
    assert sha(Path(report["fixture"]).read_bytes()) == report["fixtureHash"]
    actual = {path.relative_to(args.output).as_posix() for path in args.output.rglob("*.png")}
    listed = {item["path"].replace("\\", "/") for item in report["rendered"]}
    assert actual == listed
    assert len(actual) == len(report["rendered"])
    pixels = 0
    for item in report["rendered"]:
        path = args.output / item["path"]
        expected = reference[item["index"]]
        assert sha(path.read_bytes()) == item["pngSha256"]
        with Image.open(path) as image:
            assert image.size == (expected["pixelWidth"], expected["pixelHeight"])
            rgba = image.convert("RGBA").tobytes()
        key = "backgroundRgbaSha256" if item["layer"] == "Art" else "diagnosticRgbaSha256"
        assert sha(rgba) == expected[key] == item["rgbaSha256"]
        pixels += expected["pixelWidth"] * expected["pixelHeight"]
    assert pixels == report["previewPixels"]
    result = dict(passed=True, output=str(args.output.resolve()), reference=str(args.golden.resolve()),
                  referenceSha256=sha(args.golden.read_bytes()), pngs=len(actual), pixels=pixels,
                  inputUnchanged=True, fixtureUnchanged=True)
    (args.output / "png-level-verification.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result))


if __name__ == "__main__":
    main()

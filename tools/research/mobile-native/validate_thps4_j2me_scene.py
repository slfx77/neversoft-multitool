"""Compare an actual thps4-j2me-scene CLI export against independent Pillow pixels.

Reads original BOX/SEQ/PNG files and the export. Never launches the MIDlet.
Optional --snapshot writes the original inventory before a CLI smoke; that same
snapshot is checked after export when supplied alongside --export.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path

from PIL import Image


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--export", type=Path)
    parser.add_argument("--snapshot", type=Path)
    args = parser.parse_args()
    catalog = Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json"
    variant = next(v for v in json.loads(catalog.read_text(encoding="utf-8-sig"))["variants"]
                   if v.get("title", {}).get("id") == "thps4-j2me" and v["status"] == "imported")
    source = catalog.parent / variant["outputPath"] / "Contents"
    inventory = {p.relative_to(source).as_posix(): {"bytes": p.stat().st_size, "sha256": sha(p.read_bytes())}
                 for p in sorted(source.rglob("*")) if p.is_file()}
    if args.snapshot:
        if args.export:
            assert inventory == json.loads(args.snapshot.read_text()), "Source files changed during export"
        else:
            args.snapshot.parent.mkdir(parents=True, exist_ok=True)
            args.snapshot.write_text(json.dumps(inventory, indent=2) + "\n")
    if not args.export:
        print(json.dumps({"source_files": len(inventory), "snapshot": str(args.snapshot)}))
        return
    manifest = json.loads((args.export / "scene.json").read_text())
    assert manifest["resetWorld"] == [27, 75]
    assert manifest["resetFixedPoint"] == [27 * 256, 75 * 256]
    assert manifest["riderAnchorBeforeBox"] == [37, 84]
    assert {item["name"]: {k: item[k] for k in ("bytes", "sha256")}
            for item in manifest["sourceInventory"]} == inventory
    for item in manifest["verifiedInputs"]:
        assert inventory[item["name"]] == {k: item[k] for k in ("bytes", "sha256")}
    assert [s["asset"] for s in manifest["drawSlots"]] == [
        "tl", "tr", "hl", "hr", "uib", "hb", "vb", "sc", "ss<selected+1>l", "ss<selected+1>r"]
    assert manifest["drawSlots"][7]["initialVisibility"] == "!THPS4.B"
    results = []
    for scene in manifest["scenes"]:
        stem = ("tl", "tr")[scene["facing"]]
        seq = (source / (stem + ".seq")).read_bytes()
        lengths = [(seq[k + 2] - seq[k + 1] + 128) % 256 - 128 for k in range(seq[0] - 1)]
        lengths.append(lengths[-1])
        start = 1 + seq[0] + sum(lengths[:scene["sequence"]])
        frames = list(seq[start:start + lengths[scene["sequence"]]])
        frame = frames[scene["step"]]
        box = (source / (stem + ".box")).read_bytes()
        assert len(box) == 1 + 4 * box[0]
        x, y, width, height = struct.unpack_from("4b", box, 1 + frame * 4)
        assert scene["riderSourceStem"] == stem and scene["drawSlot"] == scene["facing"]
        assert scene["sequenceFrames"] == frames and scene["sprite"] == frame
        assert scene["sheetSourceX"] == frame * 25 and scene["boxOffset"] == [x, y]
        assert scene["drawPosition"] == [37 + x, 84 + y] and scene["spriteSize"] == [width, height]
        crop = Image.open(source / (stem + ".png")).convert("RGBA").crop((frame * 25, 0, frame * 25 + width, height))
        background_name = ("alc.png", "cal.png")[scene["index"]]
        assert scene["backgroundSource"] == background_name
        background = Image.open(source / background_name).convert("RGBA")
        assert background.size == (176, 208)
        rider = Image.new("RGBA", background.size)
        rider.paste(crop, (37 + x, 84 + y))
        composite = background.copy()
        composite.alpha_composite(crop, (37 + x, 84 + y))
        expected = {"background": background, "rider": rider, "scene": composite}
        for layer in scene["layers"]:
            pixels = Image.open(args.export / layer["output"]).convert("RGBA")
            assert pixels.size == (176, 208) and pixels.tobytes() == expected[layer["name"]].tobytes()
            assert sha(pixels.tobytes()) == layer["rgbaSha256"]
        results.append({"index": scene["index"], "stem": stem, "sequence": scene["sequence"],
                        "step": scene["step"], "rgba_sha256": sha(composite.tobytes())})
    print(json.dumps({"source_files_unchanged": len(inventory), "matched_layers": len(results) * 3,
                      "scenes": results}, indent=2))


if __name__ == "__main__":
    main()

"""Independent typed frame and ordered authored-container goldens; no game code executes."""
import argparse
import io
import json
import struct
from pathlib import Path

from PIL import Image

from render_thaw_container import Renderer, render, binding
from resolve_thaw_graph import resolved, digest


def scene_digest(scene):
    output = io.BytesIO()
    def integers(*values):
        output.write(struct.pack("<" + "i" * len(values), *values))
    def reference(value):
        integers(value["memberIndex"], value["nodeIndex"]) if value else integers(-1, -1)
    integers(*scene["viewport"])
    reference(scene["root"])
    integers(len(scene["placements"]))
    for placement in scene["placements"]:
        reference(placement["binding"]); reference(placement["parent"])
        integers(placement["childIndex"] if placement["childIndex"] is not None else -1,
                 placement["type"], int(placement["visible"]))
        integers(*placement["rectangle"], *placement["translation"])
        left, top, right, bottom = placement["clip"]
        integers(left, top, right - left, bottom - top)
    integers(len(scene["draws"]))
    for draw in scene["draws"]:
        reference(draw["placement"]); integers(0 if draw["kind"] == "image" else 1)
        integers(*draw["destination"]); reference(draw.get("source"))
        integers(*draw.get("sourceRectangle", [-1] * 4)); integers(*draw.get("color", [-1] * 3))
    return digest(output.getvalue())


def sprite_goldens(readers):
    helper = Renderer(readers, 1, 1)
    banks = []
    for _, reader in sorted(readers.items()):
        for node in reader.nodes:
            if node["type"] != 10:
                continue
            fields = helper.fields(node)
            table, source = helper.target(fields["s.m"]), helper.target(fields["s.b"])
            image = Image.open(io.BytesIO(source["png"])).convert("RGBA")
            assert len(table["values"]) % 8 == 0
            frames = []
            for offset in range(0, len(table["values"]), 8):
                values = table["values"][offset:offset + 8]
                x, y, width, height = values[:4]
                assert min(x, y, width, height) >= 0 and x + width <= image.width and y + height <= image.height
                pixels = image.crop((x, y, x + width, y + height)).tobytes()
                frames.append(dict(index=offset // 8, values=values, rgbaSha256=digest(pixels)))
            banks.append(dict(binding=binding(node), table=binding(table), image=binding(source), frames=frames))
    return banks


def golden(first, reference_output):
    report, readers = resolved(first, return_readers=True)
    scenes = render(first, reference_output)["scenes"]
    return dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                banks=sprite_goldens(readers), scenes=[dict(memberIndex=scene["memberIndex"], viewport=scene["viewport"],
                placements=len(scene["placements"]), draws=len(scene["draws"]), rgbaSha256=scene["rgbaSha256"],
                metadataSha256=scene_digest(scene)) for scene in scenes])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("reference_output", type=Path)
    args = parser.parse_args()
    print(json.dumps(golden(args.game_zero, args.reference_output), indent=2))

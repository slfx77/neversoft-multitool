#!/usr/bin/env python3
"""Source-defined Zodiac world-to-baked-image projection and rail census.

Reads original PRC/THSL bytes only. Optional overlays show straight native rail
segments; arcs/ground-following records retain endpoints without invented paths.
All runtime rail states are retained, not silently selected as active gameplay.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

import capstone
import numpy as np
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, NAMES, HANDLERS
from inspect_zodiac_scenes import read_scene, render


def i32(value):
    return (value + (1 << 31)) % (1 << 32) - (1 << 31)


def native_project(point, origin):
    x, y, z = point
    total = i32(x + y)
    half = i32(total + ((total & 0xffffffff) >> 31)) >> 1
    u = i32(origin[0] + i32(y - x))
    v = i32(origin[1] + i32(half - z))
    depth = i32(i32(-x) - y)
    return {"fixed_u": u, "fixed_v": v, "fixed_depth": depth,
            "image_x": u >> 8, "image_y": v >> 8,
            "occlusion_depth": i32(depth + 255) >> 8}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-projection"))
    parser.add_argument("--render", action="store_true")
    parser.add_argument("--golden-output", type=Path, help="Optional compact corpus reference for projection tests")
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob("*.prc")).read_bytes())
    resources = {name.removesuffix(".lvc"): decode_lvc(raw)[0] for name, _, raw in lvc_members(contents)
                 if name.removesuffix(".lvc") in NAMES}
    assert len(resources) == 9
    # LDR literal operands at 0x56D4/0x56DC, then +0x161C/+0x1620 loads.
    stride = struct.unpack_from("<I", arm, 0x57C8)[0]
    definitions = struct.unpack_from("<I", arm, 0x57CC)[0]
    assert stride == 0x1624 and definitions == 0xF8C2C
    assert struct.unpack_from("<I", arm, 0x587C)[0] == struct.unpack_from("<I", arm, 0x1539C)[0] == 0x18DC90
    assert struct.unpack_from("<I", arm, 0x5880)[0] == struct.unpack_from("<I", arm, 0x153A0)[0] == 0x18DCB4
    args.output.mkdir(parents=True, exist_ok=True)
    ranges = [("level_origin_loader", 0x56D4, 0x5710), ("origin_setter", 0x5850, 0x5884),
              ("world_projection", 0x15330, 0x153A4), ("rider_occlusion_call", 0x5FCA8, 0x5FDA0),
              ("occlusion_grid_and_depth", 0x5A1B0, 0x5A3C4)]
    decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
    code = []
    for name, start, end in ranges:
        instructions = [f"{i.address:08x} {i.mnemonic} {i.op_str}" for i in decoder.disasm(arm[start:end], start)]
        (args.output / (name + ".txt")).write_text("\n".join(instructions) + "\n")
        code.append({"name": name, "start": start, "end": end,
                     "sha256": hashlib.sha256(arm[start:end]).hexdigest()})
    rows, aggregate = [], hashlib.sha256()
    for index, name in enumerate(NAMES):
        parent = 0xA39D0 + index * 60
        definition = definitions + index * stride
        origin = struct.unpack_from("<2i", arm, definition + 0x161C)
        header = struct.unpack_from("<I", arm, parent + 52)[0]
        width, height, grid, records = struct.unpack_from("<4I", arm, header)
        pool = struct.unpack_from("<I", arm, header + 28)[0]
        offsets, cells = set(), []
        for cell in range(width * height):
            record = struct.unpack_from("<H", arm, grid + cell * 2)[0]
            node = struct.unpack_from("<H", arm, records + record * 12 + 8)[0]
            chain, visited = [], set()
            node = 0 if node == 65535 else pool + node * 8
            while node:
                assert node not in visited and len(visited) < 4096
                visited.add(node)
                rail, node = struct.unpack_from("<2I", arm, node)
                if rail:
                    offsets.add(rail)
                    chain.append(rail)
            cells.append(chain)
        rails = []
        for offset in sorted(offsets):
            snap, tangent, flags = struct.unpack_from("<3I", arm, offset)
            kind = HANDLERS[snap, tangent]
            points = [struct.unpack_from("<3i", arm, offset + 12 + i * 12) for i in range(3)]
            projected = [native_project(point, origin) for point in points]
            # Independent rational evaluation, with no 32-bit overflow in this corpus.
            p = np.asarray(points, dtype=np.int64)
            sums = p[:, 0] + p[:, 1]
            halves = np.where(sums >= 0, sums // 2, -((-sums) // 2))
            expected = np.stack([origin[0] + p[:, 1] - p[:, 0], origin[1] + halves - p[:, 2], -sums], axis=1)
            assert expected.tolist() == [[row["fixed_u"], row["fixed_v"], row["fixed_depth"]] for row in projected]
            aggregate.update(expected.astype("<i4").tobytes())
            rails.append({"offset": offset, "snap": snap, "tangent": tangent, "flags": flags,
                          "gate_index": flags >> 8, "kind": kind, "points": points, "projected": projected})
        scene = read_scene(resources[name])
        scene_size = [scene[0][7] * scene[1], scene[0][8] * scene[1]]
        parent_size = [value * 8 for value in struct.unpack_from("<2H", arm, parent)]
        if index != 7:
            assert scene_size == parent_size, (name, scene_size, parent_size)
        else:
            assert scene_size == [480, 960] and parent_size == [240, 160] and not rails
        row = {"index": index, "name": name, "parent_offset": parent, "definition_offset": definition,
               "origin_offset": definition + 0x161C, "origin": origin, "scene_size": scene_size,
               "parent_image_size": parent_size, "scene_dimensions_match": scene_size == parent_size,
               "scene_sha256": hashlib.sha256(resources[name]).hexdigest(), "rails": rails, "cell_rails": cells}
        if args.render and index != 7:
            import matplotlib
            matplotlib.use("Agg")
            import matplotlib.pyplot as plt
            from matplotlib.collections import LineCollection
            image = render(resources[name], scene)
            row["scene_rgba_sha256"] = hashlib.sha256(image.tobytes()).hexdigest()
            fig, ax = plt.subplots(figsize=(16, 16 * scene_size[1] / scene_size[0]), dpi=100)
            ax.imshow(image, interpolation="nearest")
            for conditional, color in ((False, "#00e8ff"), (True, "#ff9c22")):
                lines = [[[p["image_x"], p["image_y"]] for p in rail["projected"][:2]] for rail in rails
                         if rail["kind"] == "line" and bool(rail["gate_index"]) == conditional]
                if lines:
                    ax.add_collection(LineCollection(lines, colors=color, linewidths=1,
                                                     label="Gate index >0" if conditional else "Gate index 0"))
            ax.set_xlim(0, scene_size[0]); ax.set_ylim(scene_size[1], 0)
            ax.set_title(name + ": source-projected straight rails; all recorded gate states")
            ax.axis("off"); fig.tight_layout(pad=0.5)
            fig.savefig(args.output / (name + "-rails.png"))
            plt.close(fig)
        rows.append(row)
        print("projected", name, len(rails), "origin", origin, flush=True)
    result = {"arm_sha256": hashlib.sha256(arm).hexdigest(), "definition_table": definitions,
              "definition_stride": stride, "projection_code": code, "levels": rows,
              "rail_count": sum(len(row["rails"]) for row in rows),
              "projected_points": sum(len(row["rails"]) * 3 for row in rows),
              "projected_fixed_points_sha256": aggregate.hexdigest(),
              "scope": "Unscrolled source image coordinates; explicit authored rails, no inferred active gate state"}
    (args.output / "projection.json").write_text(json.dumps(result, indent=2) + "\n")
    if args.golden_output:
        args.golden_output.parent.mkdir(parents=True, exist_ok=True)
        args.golden_output.write_text(json.dumps(compact_reference(result), indent=2) + "\n")
    print(json.dumps({k: v for k, v in result.items() if k != "levels" and k != "projection_code"}, indent=2))


def compact_reference(result):
    rows = []
    for level in result["levels"]:
        row = {key: value for key, value in level.items() if key not in ("rails", "cell_rails")}
        raw = b"".join(struct.pack("<3i", point["fixed_u"], point["fixed_v"], point["fixed_depth"])
                       for rail in level["rails"] for point in rail["projected"])
        row["projected_fixed_points_sha256"] = hashlib.sha256(raw).hexdigest()
        row["rail_count"] = len(level["rails"])
        row["line_count"] = sum(rail["kind"] == "line" for rail in level["rails"])
        rows.append(row)
    return {"arm_sha256": result["arm_sha256"], "levels": rows,
            "projected_fixed_points_sha256": result["projected_fixed_points_sha256"],
            "projected_points": result["projected_points"]}


if __name__ == "__main__":
    main()

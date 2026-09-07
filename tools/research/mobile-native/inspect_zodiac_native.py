#!/usr/bin/env python3
"""Inspect static Zodiac PRC collision, rails and occlusion; never execute game code."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import struct
import zlib

import inspect_zodiac_lvc as lvc

NAMES = ("cal_coll", "alcatraz", "kona", "shipyard", "zoo", "london", "zone", "skatshop", "cellblock")
ARM_SHA = "d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7"
HANDLERS = {(0x81449, 0x81691): "line", (0x81769, 0x81BC1): "arc", (0x8194D, 0x81ABD): "ground-following"}


def u32(data, offset):
    return struct.unpack_from("<I", data, offset)[0]


def u16s(data):
    return [value for value, in struct.iter_unpack("<H", data)]


def maximum(data, ignore=-1):
    return max((value for value in u16s(data) if value != ignore), default=-1)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def arm_resource(prc):
    assert prc[60:68] == b"applTHSL"
    count = struct.unpack_from(">H", prc, 76)[0]
    resources = [struct.unpack_from(">4sHI", prc, 78 + i * 10) for i in range(count)]
    index = next(i for i, row in enumerate(resources) if row[:2] == (b"ARMZ", 1))
    offset = resources[index][2]
    end = resources[index + 1][2] if index + 1 < count else len(prc)
    image = zlib.decompress(prc[offset:end], 31)
    assert sha(image) == ARM_SHA
    return image, offset, end - offset


def occlusion(data, parent, bias=0):
    table = u32(data, parent + 56) - bias
    if table == -bias:
        return None
    tw, th = struct.unpack_from("<2H", data, parent)
    width, height = (tw * 8 + 32) // 64, (th * 8 + 32) // 64

    def field(name, at, flag, raw_length=0):
        offset = u32(data, table + at) - bias
        compressed = flag is None or data[table + flag] != 0
        decoded, used = lvc.decode_gba_lz(data[offset:]) if compressed else (data[offset:offset + raw_length], raw_length)
        return {"name": name, "offset": offset, "stored_bytes": used, "compressed": compressed, "data": decoded}

    elements = field("occlusion-elements", 16, None)
    map_field = field("occlusion-map", 0, 24, width * height * 2)
    assert len(map_field["data"]) == width * height * 2
    count = maximum(map_field["data"], 65535) + 1
    if not data[table + 25]:
        offset = u32(data, table + 4) - bias
        for start in (value for value in u16s(map_field["data"]) if value != 65535):
            index = start
            while True:
                assert index < 65536 and offset + (index + 1) * 12 <= len(data)
                terminal = data[offset + index * 12 + 5]
                index += 1
                if terminal:
                    break
            count = max(count, index)
    objects = field("occlusion-objects", 4, 25, count * 12)
    assert len(objects["data"]) % 12 == 0 and len(objects["data"]) >= count * 12
    needed = 0
    for at in range(0, len(objects["data"]), 12):
        rec = objects["data"][at:at + 12]
        w, h = (rec[2] - rec[0]) // 32, (rec[3] - rec[1]) // 32
        if w > 0 and h > 0:
            needed = max(needed, struct.unpack_from("<H", rec, 8)[0] // 2 + (h - 1) * rec[4] + w)
    grids = field("occlusion-grids", 8, None, needed * 2)
    metatiles = field("occlusion-metatiles", 12, 26, (maximum(grids["data"]) + 1) * 8)
    assert maximum(grids["data"]) < len(metatiles["data"]) // 8
    assert maximum(metatiles["data"]) < len(elements["data"]) // 32
    depth_base = u32(data, table + 20) - bias
    offsets = sorted({struct.unpack_from("<H", objects["data"], at + 10)[0] & ~1
                      for at in range(0, len(objects["data"]), 12)})
    profiles, depth_end = [], 0
    for relative in offsets:
        offset = depth_base + relative
        count, start_u, start_v = struct.unpack_from("<3h", data, offset)
        assert 1 <= count <= 1024
        size = 2 + count * 4
        pairs = struct.unpack_from("<" + "hh" * (count - 1), data, offset + 6)
        profiles.append({"relative_offset": relative, "offset": offset, "point_count": count,
                         "start_u": start_u, "start_v": start_v,
                         "steps": [list(pairs[i:i + 2]) for i in range(0, len(pairs), 2)],
                         "sha256": sha(data[offset:offset + size])})
        depth_end = max(depth_end, relative + size)
    return {"table_offset": table, "size": [width * 64, height * 64],
            "blocks": [map_field, objects, grids, metatiles, elements], "profiles": profiles,
            "depth_table": {"offset": depth_base, "data": data[depth_base:depth_base + depth_end]}}


def render_mask(mask):
    from PIL import Image
    mp, objects, grids, metas, elements = [field["data"] for field in mask["blocks"]]
    grid_words, meta_words = u16s(grids), u16s(metas)
    tiles = []
    for at in range(0, len(elements), 32):
        pixels = bytes(255 if value & (1 << x) else 0 for value in u16s(elements[at:at + 32]) for x in range(16))
        tiles.append(Image.frombytes("L", (16, 16), pixels))
    width, height = mask["size"]
    output = Image.new("L", (width, height))
    starts = [(cell, first) for cell, first in enumerate(u16s(mp)) if first < 0x8000]
    assert starts[0][1] == 0 and all(a[1] < b[1] for a, b in zip(starts, starts[1:]))
    for i, (cell, first) in enumerate(starts):
        end = first
        while not objects[end * 12 + 5]:
            end += 1
        end += 1
        ox, oy = cell % (width // 64) * 64, cell // (width // 64) * 64
        for k in range(first, end):
            rec = objects[k * 12:k * 12 + 12]
            w, h = (rec[2] - rec[0]) // 32, (rec[3] - rec[1]) // 32
            base = struct.unpack_from("<H", rec, 8)[0] // 2
            for gy in range(h):
                for gx in range(w):
                    meta = grid_words[base + gy * rec[4] + gx]
                    for q in range(4):
                        element = meta_words[meta * 4 + q]
                        if element == 0:
                            continue
                        tile = tiles[element]
                        px, py = ox + rec[0] + gx * 32 + q % 2 * 16, oy + rec[1] + gy * 32 + q // 2 * 16
                        output.paste(255, (px, py, px + 16, py + 16), tile)
    return Image.merge("RGBA", (output, output, output, output))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--render", type=Path)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    prc = next(lvc.zodiac_contents(args.catalog).rglob("*.prc")).read_bytes()
    image, resource_offset, resource_size = arm_resource(prc)
    gba_path = next(args.catalog.parent.glob("*Pro Skater 4*GBA*/*.gba"), None)
    gba = gba_path.read_bytes() if gba_path else None
    result = {"prc_sha256": sha(prc), "arm_sha256": sha(image), "arm_resource_offset": resource_offset,
              "arm_resource_bytes": resource_size, "gba_comparison": gba is not None, "levels": []}
    rail_digest, mask_digest, depth_digest = hashlib.sha256(), hashlib.sha256(), hashlib.sha256()
    handler_counts = collections.Counter()
    for slot, name in enumerate(NAMES):
        parent = 0xA39D0 + slot * 60
        header = u32(image, parent + 52)
        w, h = struct.unpack_from("<2I", image, header)
        grid_at, records_at, surfaces_at = struct.unpack_from("<3I", image, header + 8)
        grid = image[grid_at:grid_at + w * h * 2]
        count = maximum(grid) + 1
        records = image[records_at:records_at + count * 12]
        node_pool = u32(image, header + 28)
        nodes, rails, members = set(), {}, []
        for rec in u16s(grid):
            first = struct.unpack_from("<H", records, rec * 12 + 8)[0]
            cell_rails = []
            if first != 65535:
                node = node_pool + first * 8
                visited = set()
                while True:
                    assert node not in visited and node >= node_pool and (node - node_pool) % 8 == 0
                    nodes.add((node - node_pool) // 8)
                    visited.add(node)
                    rail, following = struct.unpack_from("<2I", image, node)
                    if rail:
                        rails[rail] = image[rail:rail + 48]
                        cell_rails.append(rail)
                    if not following:
                        break
                    node = following
            members.append(cell_rails)
        if gba is not None:
            gh = u32(gba, 0xB0D98 + slot * 60 + 52) - 0x08000000
            gg, gr = (u32(gba, gh + field) - 0x08000000 for field in (8, 12))
            assert grid == gba[gg:gg + len(grid)] and records == gba[gr:gr + len(records)]
            gn = u32(gba, gh + 28) - 0x08000000
            for cell, rec in enumerate(u16s(grid)):
                first = struct.unpack_from("<H", records, rec * 12 + 8)[0]
                expected = []
                if first != 65535:
                    node = gn + first * 8
                    while True:
                        rail, following = struct.unpack_from("<2I", gba, node)
                        if rail:
                            expected.append(gba[rail - 0x08000000 + 8:rail - 0x08000000 + 48])
                        if not following:
                            break
                        node = following - 0x08000000
                assert expected == [rails[at][8:] for at in members[cell]]
        for at, body in sorted(rails.items()):
            pair = struct.unpack_from("<2I", body)
            assert pair in HANDLERS
            handler_counts[HANDLERS[pair]] += 1
            rail_digest.update(body[8:])
        row = {"name": name, "index": slot, "parent_offset": parent, "header_offset": header,
               "grid_size": [w, h], "grid_offset": grid_at, "record_offset": records_at,
               "record_span_count": count, "surface_offset": surfaces_at, "rail_nodes_offset": node_pool,
               "node_count": len(nodes), "rail_count": len(rails), "grid_sha256": sha(grid), "records_sha256": sha(records)}
        mask = occlusion(image, parent)
        if mask:
            if gba is not None:
                gm = occlusion(gba, 0xB0D98 + slot * 60, 0x08000000)
                assert [b["data"] for b in mask["blocks"]] == [b["data"] for b in gm["blocks"]]
                assert mask["depth_table"]["data"] == gm["depth_table"]["data"]
            for block in mask["blocks"]:
                mask_digest.update(block["data"])
            if args.render:
                picture = render_mask(mask)
                mask["rgba_sha256"] = sha(picture.tobytes())
                args.render.mkdir(parents=True, exist_ok=True)
                picture.save(args.render / (name + "-occlusion.png"))
            for block in mask["blocks"]:
                data = block.pop("data")
                block.update(decoded_bytes=len(data), decoded_sha256=sha(data))
            depth = mask["depth_table"].pop("data")
            depth_digest.update(depth)
            mask["depth_table"].update(decoded_bytes=len(depth), decoded_sha256=sha(depth))
            row["occlusion"] = mask
        result["levels"].append(row)
    result.update(rail_body_aggregate_sha256=rail_digest.hexdigest(), occlusion_aggregate_sha256=mask_digest.hexdigest(),
                  rail_handlers=dict(handler_counts), depth_aggregate_sha256=depth_digest.hexdigest())
    text = json.dumps(result, indent=2)
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(text, encoding="utf-8")
    print(text)


if __name__ == "__main__":
    main()

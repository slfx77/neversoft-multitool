#!/usr/bin/env python3
"""Compare actual before/after GLBs and original N-Gage bank translations."""
import argparse
import collections
import hashlib
import json
import math
import struct
from pathlib import Path

import inspect_ngage_scene


def glb(path):
    data = path.read_bytes()
    assert struct.unpack_from("<3I", data) == (0x46546C67, 2, len(data))
    count, kind = struct.unpack_from("<2I", data, 12)
    assert kind == 0x4E4F534A
    document = json.loads(data[20:20 + count])
    size, kind = struct.unpack_from("<2I", data, 20 + count)
    assert kind == 0x004E4942 and 28 + count + size == len(data)
    return document, data[28 + count:], hashlib.sha256(data).hexdigest()


def accessor(document, blob, index):
    record = document["accessors"][index]
    assert "sparse" not in record
    view = document["bufferViews"][record["bufferView"]]
    assert view.get("buffer", 0) == 0
    code = {5120: "b", 5121: "B", 5122: "h", 5123: "H", 5125: "I", 5126: "f"}[record["componentType"]]
    width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[record["type"]]
    fmt = "<" + code * width
    size = struct.calcsize(fmt)
    start = view.get("byteOffset", 0) + record.get("byteOffset", 0)
    stride = view.get("byteStride", size)
    assert size <= stride and start + max(0, record["count"] - 1) * stride + size <= len(blob)
    return [struct.unpack_from(fmt, blob, start + row * stride) for row in range(record["count"])]


def triangles(document, blob, mesh):
    result = collections.Counter()
    for primitive in mesh["primitives"]:
        assert primitive.get("mode", 4) == 4
        positions = accessor(document, blob, primitive["attributes"]["POSITION"])
        indices = [row[0] for row in accessor(document, blob, primitive["indices"])]
        assert len(indices) % 3 == 0
        for at in range(0, len(indices), 3):
            triangle = tuple(positions[index] for index in indices[at:at + 3])
            assert all(math.isfinite(v) for point in triangle for v in point)
            # Accept primitive repartitioning but retain exact winding and data.
            result[min(triangle, triangle[1:] + triangle[:1], triangle[2:] + triangle[:2])] += 1
    return result


def compare(before_path, after_path, bank_name, source):
    before, old_blob, old_hash = glb(before_path)
    after, new_blob, new_hash = glb(after_path)
    assert len(before["meshes"]) == len(after["meshes"])
    assert len(before["nodes"]) == len(after["nodes"])
    assert before["scenes"] == after["scenes"]
    sky_indices, count = [], 0
    for index, (old, new) in enumerate(zip(before["meshes"], after["meshes"])):
        assert old.get("name", "").removeprefix("sky__") == new.get("name", "")
        assert not new.get("extras", {}).get("neversoftSky")
        old_triangles = triangles(before, old_blob, old)
        assert old_triangles == triangles(after, new_blob, new), (after_path.name, index)
        count += old_triangles.total()
        if old.get("extras", {}).get("neversoftSky"):
            sky_indices.append(index)
    moves = []
    for index, (old, new) in enumerate(zip(before["nodes"], after["nodes"])):
        if old.get("mesh") not in sky_indices:
            assert old == new, (after_path.name, index)
            continue
        mesh_name = after["meshes"][new["mesh"]]["name"]
        assert mesh_name.startswith("mesh_")
        mesh_index = int(mesh_name[5:], 16)
        object_rows = []
        for row in range(struct.unpack_from("<I", source, 8)[0]):
            at = 12 + row * 36
            if struct.unpack_from("<H", source, at + 22)[0] == mesh_index:
                object_rows.append((row, at, struct.unpack_from("<3i", source, at + 4)))
        assert len(object_rows) == 1
        row, at, raw = object_rows[0]
        expected = [raw[0] / 9216, -raw[1] / 9216, -raw[2] / 9216]
        actual = new.get("translation", new.get("matrix", [0] * 16)[12:15])
        assert all(math.isclose(a, b, rel_tol=1e-7, abs_tol=0.0001) for a, b in zip(actual, expected))
        moves.append({"node": index, "mesh": mesh_name, "bank_object": row,
                      "source_object_offset": at, "source_xyz": list(raw),
                      "old_anchor": old.get("translation", old.get("matrix", [0] * 16)[12:15]),
                      "export_translation": actual})
    return {"file": after_path.name, "before_sha256": old_hash, "after_sha256": new_hash,
            "meshes": len(after["meshes"]), "matched_triangles": count,
            "removed_inferred_sky_layers": len(sky_indices), "translation_checks": moves,
            "bank_source": bank_name, "bank_sha256": hashlib.sha256(source).hexdigest(),
            "unchanged_scene_metadata": True, "unchanged_other_node_transforms": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    _, _, members = inspect_ngage_scene.load()
    rows = [compare(args.before / (stem + ".glb"), args.after / (stem + ".glb"),
                    bank, members[bank]) for stem, bank in (("SkSF", "SkSF_O.psx"), ("SkVans", "SkVans_O.psx"))]
    text = json.dumps(rows, indent=2) + "\n"
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(text, encoding="utf-8")
    print(text, end="")


if __name__ == "__main__":
    main()

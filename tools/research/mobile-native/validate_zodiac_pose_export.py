#!/usr/bin/env python3
"""Compare actual Zodiac CLI GLBs to independent original-source pose arrays.

Runs only the multitool when --run is requested, never the supplied game.
Checks all six static models and selected nonempty clips across four animated
models, every authored triangle corner/UV at every exported source tick, the
explicit Hawk texture pixels, and every preserved raw frame header.
"""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import re
import struct
import subprocess

import numpy as np
from PIL import Image
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_model_poses import model_payloads, BANK_SHA, Q, ARM_SHA


def sha(data):
    return hashlib.sha256(data).hexdigest()


def glb(path):
    data = path.read_bytes()
    assert struct.unpack_from("<III", data) == (0x46546C67, 2, len(data))
    size, kind = struct.unpack_from("<II", data, 12)
    assert kind == 0x4E4F534A
    document = json.loads(data[20:20 + size])
    at = 20 + size
    length, kind = struct.unpack_from("<II", data, at)
    assert kind == 0x004E4942 and at + 8 + length == len(data)
    binary = data[at + 8:]

    def accessor(index):
        row = document["accessors"][index]
        dtype = {5120: "i1", 5121: "u1", 5122: "<i2", 5123: "<u2", 5125: "<u4", 5126: "<f4"}[row["componentType"]]
        width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[row["type"]]
        element_bytes = np.dtype(dtype).itemsize * width
        values = np.zeros((row["count"], width), dtype=dtype)
        if "bufferView" in row:
            view = document["bufferViews"][row["bufferView"]]
            start = view.get("byteOffset", 0) + row.get("byteOffset", 0)
            stride = view.get("byteStride", element_bytes)
            values[:] = np.ndarray(values.shape, dtype=dtype, buffer=binary,
                                   offset=start, strides=(stride, np.dtype(dtype).itemsize))
        if "sparse" in row:
            sparse = row["sparse"]
            indices = sparse["indices"]
            index_type = {5121: "u1", 5123: "<u2", 5125: "<u4"}[indices["componentType"]]
            view = document["bufferViews"][indices["bufferView"]]
            ids = np.frombuffer(binary, dtype=index_type, count=sparse["count"],
                                offset=view.get("byteOffset", 0) + indices.get("byteOffset", 0))
            stored = sparse["values"]
            view = document["bufferViews"][stored["bufferView"]]
            changes = np.frombuffer(binary, dtype=dtype, count=sparse["count"] * width,
                                    offset=view.get("byteOffset", 0) + stored.get("byteOffset", 0)).reshape(-1, width)
            assert len(ids) == 0 or (max(ids) < row["count"] and np.all(ids[1:] > ids[:-1]))
            values[ids] = changes
        if row.get("normalized"):
            values = values.astype(float) / np.iinfo(dtype).max
        return values

    return document, binary, accessor


def hawk_rgba(bank, selection=None):
    count = (struct.unpack_from("<I", bank, 52)[0] - 4) // 52
    records = [(bank[at:at + 48].split(b"\0")[0].decode(), struct.unpack_from("<I", bank, at + 48)[0])
               for at in range(4, 4 + count * 52, 52)]
    pairs = {}
    for index in range(0, count - 1, 2):
        name, start = records[index]
        _, art = records[index + 1]
        end = records[index + 2][1]
        pairs[name.removesuffix("_pal_start")] = (bank[start:art], bank[art:end])
    indices = np.zeros(4096, dtype=np.uint8)
    palette = np.zeros(256, dtype=np.uint16)
    sizes = [24, 8, 16, 16, 8, 24, 72]
    for part, name in selection or [(0, "hawk_body"), (3, "hawk_shirt01"), (2, "hawk_shorts01"), (1, "hawk_shoes01"), (5, "hawk_board01")]:
        colours, stream = pairs[name]
        assert stream[:4] == b"\x30\x00\x10\x00"
        pixels, cursor = bytearray(), 4
        while len(pixels) < 4096:
            code = stream[cursor]; cursor += 1
            if code & 128:
                pixels.extend(stream[cursor:cursor + 1] * ((code & 127) + 3)); cursor += 1
            else:
                pixels.extend(stream[cursor:cursor + code + 1]); cursor += code + 1
        assert len(pixels) == 4096 and (cursor + 3) & ~3 == len(stream)
        start = 160 + (0 if part == 6 else sum(sizes[:part]))
        declared = np.zeros(sizes[part], dtype=np.uint16)
        stored = np.frombuffer(colours, dtype="<u2")[1:1 + sizes[part]]
        declared[:len(stored)] = stored
        palette[start:start + sizes[part]] = declared
        pixels = np.frombuffer(pixels, dtype=np.uint8)
        indices[pixels != 0] = pixels[pixels != 0] + start - 1
    words = palette[indices]
    rgba = np.zeros((4096, 4), dtype=np.uint8)
    for channel in range(3):
        value = (words >> (channel * 5)) & 31
        rgba[:, channel] = (value << 3) | (value >> 2)
    rgba[:, 3] = np.where(indices == 0, 0, 255)
    return rgba.tobytes()


def source_faces(data):
    groups, first, vertex_base = {}, 0x4C, 0
    for part, count in enumerate(data[20:24]):
        for i in range(count):
            record = data[first + i * 12:first + (i + 1) * 12]
            group = groups.setdefault(record[10], [])
            group.append((np.frombuffer(record[:3], dtype=np.uint8).astype(int) + vertex_base,
                          np.frombuffer(record[4:10], dtype=np.uint8).reshape(3, 2).astype(np.float32) / 256))
        first += count * 12
        vertex_base += data[16 + part]
    return groups


def clip_frames(data, index):
    remap, table = struct.unpack_from("<2I", data, 24)
    first, count = struct.unpack_from("<2H", data, table + index * 4)
    return np.frombuffer(data, dtype="<u2", count=count, offset=remap + first * 2).astype(int)


def validate(path, model_index, clip, data, reference, texture, fps, selected_faces=None):
    document, binary, accessor = glb(path)
    points = np.asarray(reference, dtype=np.float64) / Q
    points = (points[:, :, [0, 2, 1]] * np.array([2, 2, -2])).astype(np.float32)
    faces = source_faces(data) if selected_faces is None else selected_faces
    frames = np.array([0]) if clip is None else clip_frames(data, clip)
    weights = None
    if clip is not None and document.get("animations"):
        animation = document["animations"][0]
        channel = animation["channels"][0]
        assert channel["target"]["path"] == "weights"
        sampler = animation["samplers"][channel["sampler"]]
        times = accessor(sampler["input"]).ravel()
        assert len(times) == len(frames) and np.max(np.abs(times - np.arange(len(times)) / fps)) < 1e-5
        weights = accessor(sampler["output"]).reshape(len(times), -1)
    else:
        assert all(np.array_equal(points[0], points[frame]) for frame in frames)
    maximum, triangles, corners = 0, 0, 0
    assert len(document["meshes"]) == 1
    for primitive in document["meshes"][0]["primitives"]:
        material = document["materials"][primitive["material"]]["name"]
        group = int(re.search(r"_m(\d+)", material)[1])
        authored = faces[group]
        ids = np.stack([row[0] for row in authored])
        uv = np.stack([row[1] for row in authored])
        base_triangles = points[0][ids]
        normals = np.cross(base_triangles[:, 1] - base_triangles[:, 0], base_triangles[:, 2] - base_triangles[:, 0])
        keep = np.einsum("ij,ij->i", normals, normals) >= 1e-12
        ids, uv = ids[keep], uv[keep]
        indices = accessor(primitive["indices"]).ravel().astype(int).reshape(-1, 3)
        base = accessor(primitive["attributes"]["POSITION"])
        actual_uv = accessor(primitive["attributes"]["TEXCOORD_0"])[indices]
        assert np.array_equal(actual_uv, uv), (path, group, "UV or triangle order")
        targets = np.array([accessor(target["POSITION"]) for target in primitive.get("targets", [])])
        if weights is not None:
            assert len(targets) == weights.shape[1]
        for tick, frame in enumerate(frames):
            actual = base if weights is None else base + np.einsum("i,ijk->jk", weights[tick], targets)
            assert actual[indices].shape == points[frame][ids].shape
            error = float(np.max(np.abs(actual[indices] - points[frame][ids])))
            assert error < 0.00004, (str(path), group, int(frame), error)
            maximum = max(maximum, error)
            corners += len(indices) * 3
        triangles += len(indices)
    images = 0
    for image in document.get("images", []):
        view = document["bufferViews"][image["bufferView"]]
        start = view.get("byteOffset", 0)
        decoded = Image.open(io.BytesIO(binary[start:start + view["byteLength"]])).convert("RGBA")
        assert model_index == 0 and decoded.size == (64, 64) and decoded.tobytes() == texture
        images += 1
    assert images == (1 if model_index == 0 else 0)
    return {"path": str(path), "model": model_index, "clip": clip, "source_ticks": len(frames),
            "triangles": triangles, "posed_triangle_corners": corners, "maximum_position_error": maximum,
            "images": images, "glb_sha256": sha(path.read_bytes())}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-corrected-pose-smoke"))
    parser.add_argument("--reference", type=Path, default=Path("output/mobile-zodiac-model-pose-reference"))
    parser.add_argument("--dll", type=Path)
    parser.add_argument("--run", action="store_true")
    parser.add_argument("--fps", type=float, default=37)
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    archive = next(contents.rglob("THSL.dat"))
    source_hash = sha(archive.read_bytes())
    resources = {name: decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name in ("modldata.lvc", "textures.lvc")}
    assert sha(resources["modldata.lvc"]) == BANK_SHA
    models = [data for _, _, data in model_payloads(resources["modldata.lvc"])]
    selection = []
    for index, data in enumerate(models):
        count = struct.unpack_from("<I", data, 12)[0]
        nonempty = [clip for clip in range(count) if len(clip_frames(data, clip))]
        choices = sorted({nonempty[0], nonempty[len(nonempty) // 2], nonempty[-1]}) if index == 0 else nonempty
        selection.extend((index, clip) for clip in choices)
    if args.run:
        assert args.dll and args.dll.is_file()
        args.output.mkdir(parents=True, exist_ok=True)
        jobs = [("static", [])] + [(f"model_{index:02}_clip_{clip:03}", ["--index", str(index), "--clip", str(clip), "--fps", str(args.fps)]) for index, clip in selection]
        for name, options in jobs:
            command = ["dotnet", str(args.dll), "zodiac-model", str(archive), "-o", str(args.output / name), *options]
            completed = subprocess.run(command, capture_output=True, text=True)
            (args.output / (name + ".log")).write_text(completed.stdout + completed.stderr)
            assert completed.returncode == 0, (name, completed.stdout, completed.stderr)
            print("exported", name, flush=True)
    references = []
    for index, data in enumerate(models):
        vertex_count = sum(data[16:20])
        references.append(np.fromfile(args.reference / f"model_{index:02}_positions_q30.bin", dtype="<i8").reshape(-1, vertex_count, 3))
    texture = hawk_rgba(resources["textures.lvc"])
    records = [validate(args.output / "static" / f"model_{index:02}.glb", index, None, data, references[index], texture, args.fps)
               for index, data in enumerate(models)]
    for index, clip in selection:
        records.append(validate(args.output / f"model_{index:02}_clip_{clip:03}" / f"model_{index:02}_anim_{clip:03}.glb",
                                index, clip, models[index], references[index], texture, args.fps))
    manifests = list(args.output.glob("*/zodiac-model-manifest.json"))
    headers = 0
    for path in manifests:
        manifest = json.loads(path.read_text())
        assert manifest["schemaVersion"] == 2 and manifest["nativePoseArmSha256"] == ARM_SHA
        assert manifest["sourceSha256"] == source_hash and manifest["modelBankSha256"] == BANK_SHA
        for row in manifest["models"]:
            data = models[row["index"]]
            stride, pose = struct.unpack_from("<I", data, 4)[0], struct.unpack_from("<I", data, 36)[0]
            raw = b"".join(data[pose + frame * stride:pose + frame * stride + 4] for frame in range(row["poseFrames"]))
            assert row["nativePoseSupported"] and row["nativePoseApplied"] == row["exported"]
            assert base64.b64decode(row["rawFrameHeaders"]) == raw
            headers += row["poseFrames"]
            preserved = path.parent / f"model_{row['index']:02}.s3d"
            if row["exported"]: assert preserved.read_bytes() == data
    assert sha(archive.read_bytes()) == source_hash
    result = {"exports": len(records), "manifests": len(manifests), "raw_frame_headers": headers,
              "posed_triangle_corners": sum(row["posed_triangle_corners"] for row in records),
              "maximum_position_error": max(row["maximum_position_error"] for row in records),
              "images": sum(row["images"] for row in records), "records": records}
    (args.output / "validation.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps({key: value for key, value in result.items() if key != "records"}, indent=2))


if __name__ == "__main__":
    main()

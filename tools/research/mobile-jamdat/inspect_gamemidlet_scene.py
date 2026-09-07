"""Independent, read-only GameMIDlet metadata reference from static Java loaders.

No game code is executed. See docs/formats/mobile-jamdat.md for class hashes
and bytecode offsets. An optional --export directory verifies actual CLI
manifests and exact binary/PNG artifacts. Only JSON summaries go to stdout.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct


SCHEMAS = [
    ("definitions", "definitionTableOffset", "<b7hi", "<h", True,
     "imageIndex sourceX sourceY clipWidth clipHeight extentX extentY extentDepth flags"),
    ("backgroundDefinitions", "backgroundDefinitionTableOffset", "<bbhbbb4h", "<b", True,
     "imageIndex flags verticalOrigin depthExtent authoredE authoredF sourceX sourceY tileWidth tileHeight"),
    ("layers", "layerTableOffset", "<bb", "<b", False, "initialSegmentIndex parallaxShift"),
    ("segments", "segmentTableOffset", "<bb3h", "<b", False,
     "layer definitionIndex repeatOrGapLength elevation depth"),
    ("instances", "instanceTableOffset", "<b4hb5h", "<h", False,
     "definitionIndex x elevation depth stateBits layer extentX extentY extentDepth authoredJ authoredK"),
]


def signed32(value):
    return (value + 2**31) % 2**32 - 2**31


def fingerprint(scene):
    """All typed authored values, offsets, derived endpoints and ordered IDs."""
    values = []
    for name, offset_name, _, _, marker, fields in SCHEMAS:
        if marker:
            values.append(scene["definitionMarker" if name == "definitions" else "backgroundMarker"])
        records = scene[name]
        values.extend([scene[offset_name], len(records)])
        for record in records:
            values.extend([record["index"], record["metadataOffset"]])
            values.extend(record[field] for field in fields.split())
            if name == "segments":
                values.extend([record["cumulativeStartX"], record["cumulativeEndXExclusive"]])
    offsets = scene["adjacencyOffsets"]
    values.extend([scene["adjacencyHeaderOffset"], offsets[-1], len(offsets), *offsets])
    for record in scene["adjacency"]:
        values.extend([record["index"], record["offset"], record["endOffset"], len(record["instanceIds"]), *record["instanceIds"]])
    values.append(scene["metadataEnd"])
    return hashlib.sha256(struct.pack("<" + "i" * len(values), *values)).hexdigest()


def inspect(path, export=None):
    source = path.read_bytes()
    length = struct.unpack_from("<i", source)[0]
    metadata = source[4:4 + length]
    assert len(metadata) == length and metadata[0] == 3
    count = struct.unpack_from("<h", metadata, 1)[0]
    position = 3
    payload = 4 + length
    resources = []
    for index in range(count):
        end = metadata.index(0, position)
        name = metadata[position:end].decode("ascii")
        kind, extra = struct.unpack_from("<bb", metadata, end + 1)
        position = end + 3
        assert kind in (1, 2)
        png = None
        if kind == 1:
            size = struct.unpack_from("<i", source, payload)[0]
            payload += 4
            png = source[payload:payload + size]
            assert size > 0 and len(png) == size and png[:8] == b"\x89PNG\r\n\x1a\n"
            payload += size
        resources.append(dict(index=index, name=name, kind=kind, extra=extra, png=png))
    assert payload == len(source)
    scene = {}
    for name, offset_name, fmt, count_fmt, has_marker, fields in SCHEMAS:
        scene[offset_name] = position
        if has_marker:
            scene["definitionMarker" if name == "definitions" else "backgroundMarker"] = metadata[position]
            position += 1
        count = struct.unpack_from(count_fmt, metadata, position)[0]
        position += struct.calcsize(count_fmt)
        assert count >= 0
        records = []
        for index in range(count):
            values = struct.unpack_from(fmt, metadata, position)
            record = dict(index=index, metadataOffset=position)
            record.update(zip(fields.split(), values))
            records.append(record)
            position += struct.calcsize(fmt)
        scene[name] = records
    scene["adjacencyHeaderOffset"] = position
    size = struct.unpack_from("<h", metadata, position)[0]
    assert size >= 2
    position += 2
    adjacency = metadata[position:position + size]
    assert len(adjacency) == size and position + size == length
    scene["metadataEnd"] = position + size
    offset_count = len(scene["instances"]) + 1
    offsets = struct.unpack_from("<" + "H" * offset_count, adjacency)
    assert offsets[0] == 2 * offset_count and offsets[-1] == size
    assert all(a <= b <= size for a, b in zip(offsets, offsets[1:]))
    scene["adjacencyOffsets"] = list(offsets)
    scene["adjacency"] = [dict(index=i, offset=a, endOffset=b, instanceIds=list(adjacency[a:b]))
                          for i, (a, b) in enumerate(zip(offsets, offsets[1:]))]
    for definition in scene["definitions"] + scene["backgroundDefinitions"]:
        assert 0 <= definition["imageIndex"] < len(resources)
    for instance in scene["instances"]:
        assert 0 <= instance["definitionIndex"] < len(scene["definitions"])
        assert 0 <= instance["layer"] < len(scene["layers"])
    for layer in scene["layers"]:
        assert 0 <= layer["initialSegmentIndex"] < len(scene["segments"])
    for group in scene["adjacency"]:
        assert all(0 <= index < len(scene["instances"]) for index in group["instanceIds"])
    cursor = 0
    last_layer = 0
    for segment in scene["segments"]:
        assert 0 <= segment["layer"] < len(scene["layers"])
        if segment["layer"] != last_layer:
            cursor = 0
            last_layer = segment["layer"]
        segment["cumulativeStartX"] = cursor
        definition = segment["definitionIndex"]
        segment["isGap"] = definition < 0
        width = 1 if definition < 0 else scene["backgroundDefinitions"][definition]["tileWidth"]
        cursor = signed32(cursor + segment["repeatOrGapLength"] * width)
        segment["cumulativeEndXExclusive"] = cursor
        segment["nativeEndX"] = signed32(cursor - 1)
    digest = fingerprint(scene)
    if export:
        manifest = json.loads((export / "scene.json").read_text(encoding="utf-8"))
        assert manifest["sourceSha256"] == hashlib.sha256(source).hexdigest()
        actual = manifest["scene"]
        for key, value in scene.items():
            assert actual[key] == value, (path, key)
        assert fingerprint(actual) == digest
        assert (export / manifest["metadataFile"]).read_bytes() == metadata
        assert (export / manifest["adjacencyFile"]).read_bytes() == adjacency
        for resource in resources:
            if resource["png"] is not None:
                assert (export / manifest["imageFiles"][str(resource["index"])]).read_bytes() == resource["png"]
        if manifest.get("viewImageFile") is None:
            assert "no rendered scene" in manifest["limitations"]
    present = sum(resources[scene["definitions"][item["definitionIndex"]]["imageIndex"]]["png"] is not None
                  for item in scene["instances"])
    return dict(source=str(path), metadataLength=length, sourceSha256=hashlib.sha256(source).hexdigest(),
                typedSha256=digest, counts={key: len(scene[key]) for key, *_ in SCHEMAS},
                adjacencyBytes=size, placedImagesPresent=present, exportVerified=bool(export))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--export", type=Path)
    args = parser.parse_args()
    if args.input.is_dir():
        results = [inspect(args.input / f"l{i}.bin", args.export / f"level_{i:02d}" if args.export else None)
                   for i in range(7)]
    else:
        results = [inspect(args.input, args.export)]
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    main()

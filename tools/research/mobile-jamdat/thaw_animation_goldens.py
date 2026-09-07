"""Independent native table/binding metadata and all 1,128 authored skater pose goldens.

Reads original graphs and the source-derived Pillow render reference. It never
executes game classes. Little-endian signed int32 metadata digests include every
pose/draw field in the order documented by pose_digest below.
"""
import argparse
import copy
import json
import struct
from pathlib import Path

from inspect_thaw_tracks import inspect
from render_thaw_container import Renderer, binding
from render_thaw_skater import render
from resolve_thaw_graph import resolved, digest


def rectangle(values):
    return dict(zip(("x", "y", "width", "height"), values))


def pose_digest(pose):
    values = []
    def integer(value):
        values.append(value)
    def reference(value):
        values.extend((value["memberIndex"], value["nodeIndex"]))
    def rect(value):
        values.extend(value[key] for key in ("x", "y", "width", "height"))
    integer(pose["sequenceIndex"]); reference(pose["table"])
    for key in ("requestedMilliseconds", "periodMillisecondsPosition", "positiveDirection", "periodMilliseconds", "width", "height"):
        integer(int(pose[key]))
    integer(len(pose["draws"]))
    for draw in pose["draws"]:
        integer(draw["partIndex"])
        for key in ("bank", "frameTable", "image", "action"):
            reference(draw[key])
        for key in ("trackIndex", "keyIndex", "nextKeyIndex", "sampledValue", "fixedPointValue", "frameIndex"):
            integer(draw[key])
        rect(draw["sourceRectangle"]); rect(draw["destination"])
        integer(draw["logicalWidth"]); integer(draw["logicalHeight"])
    return digest(struct.pack("<" + "i" * len(values), *values))


def expected(first, reference_directory):
    report, readers = resolved(first, return_readers=True)
    source = inspect(first)
    helper = Renderer(readers, 1, 1)
    # Regenerate the reference independently of any C# output.
    rendered = render(first, reference_directory)
    model = {key: copy.deepcopy(source[key]) for key in ("tables", "actions", "skaterSequences", "skaterParts", "skaterCreationOrder")}
    for table in model["tables"]:
        del table["keyCount"]
    for part in model["skaterParts"]:
        bank = readers[part["bank"]["memberIndex"]].nodes[part["bank"]["nodeIndex"]]
        fields = helper.fields(bank)
        part["frameTable"] = binding(helper.target(fields["s.m"]))
        part["image"] = binding(helper.target(fields["s.b"]))
    root = readers[18].roots[0]
    fields = helper.fields(root)
    model["skaterRoot"] = binding(root)
    model["skaterViewport"] = rectangle([fields[name]["value"] for name in ("m.ab", "m.bI", "m.bB", "m.aQ")])
    poses = []
    for pose in rendered["poses"]:
        draws = []
        for draw in pose["draws"]:
            part = model["skaterParts"][draw["partIndex"]]
            draws.append(dict(partIndex=part["index"], bank=part["bank"], frameTable=part["frameTable"], image=part["image"],
                              action=part["action"], trackIndex=part["trackIndex"], keyIndex=pose["keyIndex"], nextKeyIndex=pose["keyIndex"],
                              sampledValue=draw["authoredValue"], fixedPointValue=draw["authoredValue"] << 16,
                              frameIndex=draw["frameIndex"], sourceRectangle=rectangle(draw["sourceRectangle"]),
                              destination=rectangle(draw["destination"]), logicalWidth=rendered["width"], logicalHeight=rendered["height"]))
        value = dict(sequenceIndex=pose["sequenceIndex"], table=model["skaterSequences"][pose["sequenceIndex"]]["table"],
                     requestedMilliseconds=pose["milliseconds"], periodMillisecondsPosition=pose["milliseconds"],
                     positiveDirection=pose["positiveDirection"], periodMilliseconds=pose["periodMilliseconds"],
                     width=rendered["width"], height=rendered["height"], draws=draws)
        poses.append(dict(ordinal=pose["keyIndex"], pose=value, rgbaSha256=pose["rgbaSha256"], metadataSha256=pose_digest(value)))
    return dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                callerSha256={name: digest((first.parent / name).read_bytes()) for name in ("h.class", "a.class", "k.class", "THAW.class")},
                animation=model, poses=poses)


def golden(first, reference_directory):
    result = expected(first, reference_directory)
    result["poses"] = [dict(sequenceIndex=item["pose"]["sequenceIndex"], milliseconds=item["pose"]["requestedMilliseconds"],
                            positiveDirection=item["pose"]["positiveDirection"], rgbaSha256=item["rgbaSha256"],
                            metadataSha256=item["metadataSha256"]) for item in result["poses"]]
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variants", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--reference-output", type=Path, default=Path("TestOutput/thaw-skater-reference"))
    args = parser.parse_args()
    rows = []
    for prefix in ("0548febde51e", "1330e9a8a317"):
        first = next(args.variants.glob(prefix + "*/Contents/game.0"))
        rows.append(golden(first, args.reference_output / prefix))
    args.output.write_text(json.dumps(rows, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(dict(profiles=len(rows), poses=sum(len(row["poses"]) for row in rows), bytes=args.output.stat().st_size)))

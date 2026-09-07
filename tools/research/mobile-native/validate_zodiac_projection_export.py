#!/usr/bin/env python3
"""Run the real Zodiac projection CLI and compare all outputs with original-source references."""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image
from inspect_zodiac_lvc import zodiac_contents


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-projection-smoke"))
    parser.add_argument("--reference", type=Path, default=Path("output/mobile-zodiac-projection/projection.json"))
    parser.add_argument("--baseline", type=Path, default=Path("output/zodiac-native-depth-smoke"))
    parser.add_argument("--skip-run", action="store_true")
    parser.add_argument("--render", action="store_true")
    args = parser.parse_args()
    contents = zodiac_contents(Path("Sample/Builds/mobile-catalog.json"))
    prc = next(contents.rglob("*.prc"))
    archive = next(contents.rglob("THSL.dat"))
    source_hashes = {str(path): sha(path.read_bytes()) for path in (prc, archive)}
    reference = json.loads(args.reference.read_text())
    baseline = json.loads((args.baseline / "zodiac-native-manifest.json").read_text())
    args.output.mkdir(parents=True, exist_ok=True)
    if not args.skip_run:
        command = ["dotnet", str(args.cli.resolve()), "zodiac-native", str(prc.resolve()),
                   "--scene-art", str(archive.resolve()), "-o", str(args.output.resolve())]
        with (args.output / "cli.log").open("w") as log:
            subprocess.run(command, stdout=log, stderr=subprocess.STDOUT, check=True)
    result = json.loads((args.output / "zodiac-native-manifest.json").read_text())
    assert result["schemaVersion"] == 2
    assert result["sourceSha256"] == source_hashes[str(prc)]
    assert result["sceneArchiveSha256"] == source_hashes[str(archive)]
    assert result["armSha256"] == reference["arm_sha256"]
    aggregate = hashlib.sha256()
    block_count = point_count = rail_count = image_count = object_count = profile_count = 0
    rows = []
    ns = {"s": "http://www.w3.org/2000/svg"}
    for expected, actual, previous in zip(reference["levels"], result["levels"], baseline["levels"], strict=True):
        assert expected["index"] == actual["index"] == previous["index"]
        assert expected["name"] == actual["name"] == previous["name"]
        name = actual["name"]
        projection = actual["projection"]
        assert projection["routineOffset"] == 0x15330
        for key, value in (("definitionOffset", expected["definition_offset"]), ("originOffset", expected["origin_offset"]),
                           ("originU", expected["origin"][0]), ("originV", expected["origin"][1]),
                           ("nativeImageWidth", expected["parent_image_size"][0]), ("nativeImageHeight", expected["parent_image_size"][1]),
                           ("sceneWidth", expected["scene_size"][0]), ("sceneHeight", expected["scene_size"][1]),
                           ("dimensionsMatch", expected["scene_dimensions_match"]), ("sceneDecodedSha256", expected["scene_sha256"])):
            assert projection[key] == value, (name, key, projection[key], value)
        assert actual["cellRailOffsets"] == expected["cell_rails"] == previous["cellRailOffsets"]
        for block, old_block in zip(actual["blocks"], previous["blocks"], strict=True):
            assert block == old_block
            assert sha((args.output / block["outputName"]).read_bytes()) == block["decodedSha256"]
            block_count += 1
        if "occlusion" in actual:
            mask = actual["occlusion"]
            for key in ("depthProfiles", "objects", "tableOffset", "width", "height"):
                assert mask[key] == previous["occlusion"][key]
            image = np.asarray(Image.open(args.output / mask["outputName"]).convert("RGBA"))
            old_image = np.asarray(Image.open(args.baseline / mask["outputName"]).convert("RGBA"))
            assert np.array_equal(image, old_image)
            object_count += len(mask["objects"]); profile_count += len(mask["depthProfiles"])
        for rail, wanted, old_rail in zip(actual["rails"], expected["rails"], previous["rails"], strict=True):
            assert {key: value for key, value in rail.items() if key != "projected"} == old_rail
            assert rail["offset"] == wanted["offset"] and rail["flags"] == wanted["flags"]
            for i, point_name in enumerate(("p0", "p1", "centre")):
                assert rail[point_name] == wanted["points"][i]
                point = rail["projected"][point_name]; target = wanted["projected"][i]
                for key, source_key in (("fixedU", "fixed_u"), ("fixedV", "fixed_v"), ("fixedDepth", "fixed_depth"),
                                        ("imageX", "image_x"), ("imageY", "image_y"), ("occlusionDepth", "occlusion_depth")):
                    assert point[key] == target[source_key]
                aggregate.update(struct.pack("<3i", point["fixedU"], point["fixedV"], point["fixedDepth"]))
                point_count += 1
            rail_count += 1
        if not expected["scene_dimensions_match"]:
            assert "atlas" in projection["unmatchedReason"] and "railOutputName" not in projection
            assert not (args.output / name / "rails.svg").exists()
            continue
        image = np.asarray(Image.open(args.output / projection["sceneOutputName"]).convert("RGBA"))
        assert list(image.shape[:2][::-1]) == expected["scene_size"]
        assert sha(image.tobytes()) == expected["scene_rgba_sha256"]
        tree = ET.parse(args.output / projection["railOutputName"])
        root = tree.getroot()
        assert root.attrib["viewBox"] == f"0 0 {image.shape[1]} {image.shape[0]}"
        image_ref = root.find("s:image", ns)
        assert image_ref.attrib["href"] == "scene.png"
        groups = root.findall("s:g", ns)
        lines = []
        for group, wanted in zip(groups, expected["rails"], strict=True):
            assert int(group.attrib["data-offset"]) == wanted["offset"]
            assert int(group.attrib["data-flags"]) == wanted["flags"]
            assert int(group.attrib["data-gate-index"]) == wanted["gate_index"]
            assert group.attrib["data-kind"] == wanted["kind"]
            p0, p1 = wanted["projected"][:2]
            line = group.find("s:line", ns)
            if wanted["kind"] == "line":
                assert line is not None and not group.findall("s:circle", ns)
                assert [int(line.attrib[key]) for key in ("x1", "y1", "x2", "y2")] == [p0["image_x"], p0["image_y"], p1["image_x"], p1["image_y"]]
                lines.append(([[p0["image_x"], p0["image_y"]], [p1["image_x"], p1["image_y"]]], group.attrib["stroke"]))
            else:
                assert line is None
                circles = group.findall("s:circle", ns)
                assert len(circles) == 2
                for circle, point in zip(circles, (p0, p1), strict=True):
                    assert int(circle.attrib["cx"]) == point["image_x"] and int(circle.attrib["cy"]) == point["image_y"]
        if args.render and name in ("cal_coll", "london"):
            import matplotlib
            matplotlib.use("Agg")
            import matplotlib.pyplot as plt
            from matplotlib.collections import LineCollection
            fig, ax = plt.subplots(figsize=(16, 16 * image.shape[0] / image.shape[1]), dpi=100)
            ax.imshow(image, interpolation="nearest")
            ax.add_collection(LineCollection([item[0] for item in lines], colors=[item[1] for item in lines], linewidths=1))
            ax.set_xlim(0, image.shape[1]); ax.set_ylim(image.shape[0], 0); ax.axis("off")
            ax.set_title(name + ": actual exported artwork and SVG straight segments")
            fig.tight_layout(pad=0.5); fig.savefig(args.output / (name + "-preview.png")); plt.close(fig)
        image_count += 1
        rows.append({"name": name, "scene_rgba_sha256": sha(image.tobytes()), "svg_rails": len(groups)})
        print("validated", name, len(groups), "rails", flush=True)
    for path in (prc, archive):
        assert sha(path.read_bytes()) == source_hashes[str(path)]
    assert block_count == 84 and rail_count == 2139 and point_count == 6417 and image_count == 8
    assert object_count == 14078 and profile_count == 725
    assert aggregate.hexdigest() == reference["projected_fixed_points_sha256"]
    proof = {"source_hashes_unchanged": source_hashes, "blocks": block_count, "rails": rail_count,
             "projected_points": point_count, "projected_fixed_points_sha256": aggregate.hexdigest(),
             "scene_images": image_count, "unchanged_occlusion_images": 8, "occlusion_objects": object_count,
             "depth_profiles": profile_count, "levels": rows}
    (args.output / "validation.json").write_text(json.dumps(proof, indent=2) + "\n")
    if args.render:
        render_contact(args.output, result["levels"])
    print(json.dumps({key: value for key, value in proof.items() if key != "levels"}, indent=2))


def render_contact(output, levels):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib.collections import LineCollection
    fig, axes = plt.subplots(2, 4, figsize=(20, 10), dpi=100)
    active = [level for level in levels if level["projection"]["dimensionsMatch"]]
    ns = {"s": "http://www.w3.org/2000/svg"}
    for ax, level in zip(axes.flat, active, strict=True):
        projection = level["projection"]
        image = Image.open(output / projection["sceneOutputName"]).convert("RGBA")
        width, height = image.size
        image.thumbnail((600, 500), Image.Resampling.NEAREST)
        ax.imshow(image, interpolation="nearest", extent=[0, width, height, 0])
        root = ET.parse(output / projection["railOutputName"]).getroot()
        lines, colors = [], []
        for group in root.findall("s:g", ns):
            line = group.find("s:line", ns)
            if line is None: continue
            lines.append([[int(line.attrib["x1"]), int(line.attrib["y1"])], [int(line.attrib["x2"]), int(line.attrib["y2"])]])
            colors.append(group.attrib["stroke"])
        ax.add_collection(LineCollection(lines, colors=colors, linewidths=0.6))
        ax.set_xlim(0, width); ax.set_ylim(height, 0); ax.axis("off"); ax.set_title(level["name"])
    fig.suptitle("Actual Zodiac scene artwork and source-projected straight rails — all recorded gate states")
    fig.tight_layout(); fig.savefig(output / "all-levels-contact.png"); plt.close(fig)


if __name__ == "__main__":
    main()

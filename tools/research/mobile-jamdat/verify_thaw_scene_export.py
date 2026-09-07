"""Verify actual thaw-scene outputs against the independent bytecode-derived reference.

Checks all frame fields/pixels, complete ordered scene placement/draw fields and
pixels, original member bytes, complete resolved graphs and source fingerprints.
--run-cli invokes only an already-built multitool DLL; no Java game executes.
"""
import argparse
import json
import subprocess
from pathlib import Path

from PIL import Image

from render_thaw_container import Renderer, binding
from resolve_thaw_graph import resolved
from inspect_thaw_graph import members, digest
from thaw_art_goldens import sprite_goldens, scene_digest
from verify_thaw_export import source_hashes, node_manifest
from render_thaw_timed_scene import inspect as inspect_timing, sample as sample_timing


def rectangle(values):
    return dict(zip(("x", "y", "width", "height"), values))


def scene_manifest(scene):
    placements, draws = [], []
    for placement in scene["placements"]:
        left, top, right, bottom = placement["clip"]
        placements.append(dict(binding=placement["binding"], parent=placement["parent"], childIndex=placement["childIndex"],
                               type=placement["type"], visible=placement["visible"], rectangle=rectangle(placement["rectangle"]),
                               translationX=placement["translation"][0], translationY=placement["translation"][1],
                               clip=rectangle((left, top, right - left, bottom - top))))
    for draw in scene["draws"]:
        draws.append(dict(placement=draw["placement"], kind=draw["kind"], destination=rectangle(draw["destination"]),
                          source=draw.get("source"), sourceRectangle=rectangle(draw["sourceRectangle"]) if "sourceRectangle" in draw else None,
                          color=draw.get("color")))
    return dict(root=scene["root"], viewport=rectangle(scene["viewport"]), placements=placements, draws=draws)


def verify(first, output, cli=None, milliseconds=None):
    first, output = first.resolve(), output.resolve()
    before = source_hashes(first.parent)
    run = None
    if cli is not None:
        command = ["dotnet", str(cli.resolve()), "thaw-scene", str(first), "-o", str(output)]
        if milliseconds is not None:
            command += ["--milliseconds", str(milliseconds)]
        process = subprocess.run(command,
                                 text=True, capture_output=True, timeout=600)
        run = dict(exitCode=process.returncode, stdout=process.stdout, stderr=process.stderr)
        assert process.returncode == 0, run
    joined, entries = members(first)
    report, readers = resolved(first, return_readers=True)
    actual = json.loads((output / "scene.json").read_text(encoding="utf-8"))
    expected_keys = {"source", "joinedSha256", "profile", "loaderSha256", "languageCode", "resourceKeys", "originals", "spriteBanks", "scenes", "limitations"}
    if milliseconds is not None:
        expected_keys.add("timing")
    assert set(actual) == expected_keys
    assert Path(actual["source"]).resolve() == first
    assert actual["joinedSha256"] == digest(joined) and actual["profile"] == report["profile"]
    assert actual["loaderSha256"] == report["classSha256"] and actual["languageCode"] == 7
    assert actual["resourceKeys"] == report["resourceKeys"]
    assert ("before actions" if milliseconds is None else "absolute sprite-frame") in actual["limitations"]
    assert "Empty frames remain explicit" in actual["limitations"]
    files = {"scene.json"}
    for index, (offset, raw) in enumerate(entries):
        reader = readers[index]; header = reader.header
        raw_name, graph_name = f"original/member_{index:03}.bin", f"original/member_{index:03}.json"
        original = dict(memberIndex=index, offset=offset, size=len(raw), sha256=digest(raw), originalFile=raw_name, graphFile=graph_name)
        assert actual["originals"][index] == original
        assert (output / raw_name).read_bytes() == raw
        references = [dict(reference, memberIndex=reference.get("memberIndex") if reference["scope"] == "external" else None) for reference in reader.references]
        expected = dict(rawFlag=header["flag"], dependencyMetadata=header["dependencyMetadata"], declaredRoots=header["roots"],
                        declaredNodes=header["nodes"], dataOffset=header["dataOffset"], parsedEndOffset=reader.position,
                        complete=True, unsupportedReason=None, roots=[root["index"] if root else None for root in reader.roots],
                        rootMemberIndices=[root["memberIndex"] if root and root["memberIndex"] != index else None for root in reader.roots],
                        externalTables=report["members"][index]["externalTables"],
                        nodes=[node_manifest(node, index, True) for node in reader.nodes], references=references)
        assert json.loads((output / graph_name).read_text(encoding="utf-8")) == expected, (index, "complete original graph metadata")
        files.update((raw_name, graph_name))
    assert len(actual["originals"]) == len(entries)
    banks = sprite_goldens(readers)
    assert len(banks) == len(actual["spriteBanks"])
    frame_count = empty_frames = frame_pixels = 0
    for bank, exported in zip(banks, actual["spriteBanks"]):
        expected_frames = []
        for frame in bank["frames"]:
            x, y, width, height, ox, oy, logical_w, logical_h = frame["values"]
            empty = width == 0 or height == 0
            name = None if empty else f"sprites/member_{bank['binding']['memberIndex']:03}_node_{bank['binding']['nodeIndex']:05}/frame_{frame['index']:05}.png"
            decoded = dict(index=frame["index"], sourceX=x, sourceY=y, width=width, height=height, offsetX=ox, offsetY=oy,
                           logicalWidth=logical_w, logicalHeight=logical_h, empty=empty)
            expected_frames.append(dict(frame=decoded, png=name, rgbaSha256=frame["rgbaSha256"]))
            if name:
                image = Image.open(output / name).convert("RGBA")
                assert image.size == (width, height) and digest(image.tobytes()) == frame["rgbaSha256"], name
                files.add(name)
            frame_count += 1; empty_frames += empty; frame_pixels += width * height
        assert exported == dict(binding=bank["binding"], table=bank["table"], image=bank["image"], frames=expected_frames)
    scenes = []
    timing, frame_overrides = None, {}
    if milliseconds is not None:
        model = inspect_timing(readers)
        sampled = []
        for member in (25, 27, 29):
            value, overrides = sample_timing(readers, model, member, milliseconds)
            sampled.append(value); frame_overrides[member] = overrides
        timing = dict(milliseconds=milliseconds,
                      callerSha256={name: digest((first.parent / name).read_bytes()) for name in ("h.class", "a.class", "k.class", "THAW.class")},
                      clocks=model["clocks"], tables=model["tables"], samples=sampled)
        assert actual["timing"] == timing, "complete authored scene clock/action/sample provenance"
    assert len(actual["scenes"]) == 3
    for member, exported in zip((25, 27, 29), actual["scenes"]):
        root = readers[member].roots[0]
        fields = Renderer.fields(root)
        viewport = [fields[name]["value"] for name in ("m.ab", "m.bI", "m.bB", "m.aQ")]
        renderer = Renderer(readers, viewport[2], viewport[3], viewport[:2], frame_overrides.get(member)); renderer.draw(root)
        scene = dict(root=binding(root), viewport=viewport, placements=renderer.placements, draws=renderer.draws)
        name = f"scenes/member_{member:03}.png"
        rgba = digest(renderer.image.tobytes())
        assert exported == dict(memberIndex=member, png=name, rgbaSha256=rgba, view=scene_manifest(scene)), (member, "scene complete metadata")
        image = Image.open(output / name).convert("RGBA")
        assert image.size == tuple(viewport[2:]) and image.tobytes() == renderer.image.tobytes(), (member, "scene pixels")
        files.add(name)
        scenes.append(dict(memberIndex=member, viewport=viewport, placements=len(renderer.placements), draws=len(renderer.draws),
                           rgbaSha256=rgba, metadataSha256=scene_digest(scene)))
    actual_files = {file.relative_to(output).as_posix() for file in output.rglob("*") if file.is_file()}
    assert files == actual_files, ("unexpected output artifact set", sorted(files - actual_files), sorted(actual_files - files))
    assert source_hashes(first.parent) == before, "Original source changed"
    return dict(profile=report["profile"], source=str(first), output=str(output), loaderSha256=report["classSha256"],
                joinedSha256=digest(joined), originalMembers=len(entries), spriteBanks=len(banks), frames=frame_count,
                emptyFrames=empty_frames, framePixels=frame_pixels, scenes=scenes, outputFiles=len(files),
                sourceFiles=len(before), sourceHashes=before, sourceHashesUnchanged=True, milliseconds=milliseconds,
                timedActions=sum(len(item["actions"]) for item in timing["samples"]) if timing else 0, cli=run)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--run-cli", type=Path)
    parser.add_argument("--milliseconds", type=int)
    args = parser.parse_args()
    print(json.dumps(verify(args.game_zero, args.output, args.run_cli, args.milliseconds), indent=2))

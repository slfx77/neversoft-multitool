"""Source-bound absolute THAW scene frame actions at signed millisecond times.

The five 1.2.67 scene targets use zero-origin unpaused 1.0-speed k clocks and
absolute property7 actions. 1.0.83 has no authored scene clocks. Frames are
overridden in memory; original graph fields and placement rectangles remain raw.
"""
import argparse
import json
from pathlib import Path

from inspect_thaw_tracks import table as read_table
from render_thaw_container import Renderer, binding
from resolve_thaw_graph import resolved, digest
from thaw_art_goldens import scene_digest


def inspect(readers):
    helper = Renderer(readers, 1, 1)
    clocks, tables = [], {}
    for member in (25, 27, 29):
        roots = readers[member].roots
        assert len(roots) in (1, 2) and roots[0]["type"] == 4
        clock = dict(memberIndex=member, root=binding(roots[0]), clock=None, initialMilliseconds=None,
                     rawPaused=None, speedFixedPoint=None, actions=[])
        if len(roots) == 2:
            native = roots[1]; fields = helper.fields(native)
            assert native["type"] == 19
            initial, paused, speed = [fields[name]["value"] for name in ("k.e", "k.d", "k.f")]
            assert (initial, paused, speed) == (0, 0, 65536)
            clock.update(clock=binding(native), initialMilliseconds=initial, rawPaused=paused, speedFixedPoint=speed)
            for order in range(fields["k.count"]["value"]):
                action = helper.target(fields[f"k.c[{order}]"]); af = helper.fields(action)
                target = helper.target(af["e.b"]); tf = helper.fields(target)
                assert action["type"] == 20 and target["type"] == 14
                assert af["e.f"]["value"] == 7 and af["e.enabled"]["value"] != 0
                table_node = helper.target(af["a.h"]); parsed = read_table(table_node); del parsed["keyCount"]
                tables.setdefault((table_node["memberIndex"], table_node["index"]), parsed)
                assert parsed["components"] == 1 and parsed["interpolation"] == 0 and parsed["fractionalBits"] == 0
                bank = helper.target(tf["h.aU"]); bf = helper.fields(bank)
                frames = helper.target(bf["s.m"])
                clock["actions"].append(dict(order=order, binding=binding(action), target=binding(target), propertyId=7,
                                             rawAbsolute=af["e.enabled"]["value"], trackIndex=af["a.e"]["value"], table=binding(table_node),
                                             bank=binding(bank), frameTable=binding(frames), image=binding(helper.target(bf["s.b"])),
                                             initialFrameIndex=tf["h.d"]["value"] % (len(frames["values"]) // 8)))
        clocks.append(clock)
    return dict(clocks=clocks, tables=list(tables.values()))


def sample(readers, model, member, milliseconds):
    clock = next(clock for clock in model["clocks"] if clock["memberIndex"] == member)
    tables = {(item["binding"]["memberIndex"], item["binding"]["nodeIndex"]): item for item in model["tables"]}
    result = dict(memberIndex=member, clock=clock["clock"], requestedMilliseconds=milliseconds,
                  clockMilliseconds=milliseconds if clock["clock"] else None, actions=[])
    overrides = {}
    for action in clock["actions"]:
        table = tables[(action["table"]["memberIndex"], action["table"]["nodeIndex"])]
        position = milliseconds % table["periodMilliseconds"] if table["periodMilliseconds"] else milliseconds
        key = max((index for index, time in enumerate(table["keyMilliseconds"]) if time <= position), default=-1)
        if key < 0:
            key = len(table["keyMilliseconds"]) - 1 if table["periodMilliseconds"] else 0
        value = table["channels"][action["trackIndex"]]["keyValues"][key][0]
        frame_values = readers[action["frameTable"]["memberIndex"]].nodes[action["frameTable"]["nodeIndex"]]["values"]
        frame = value % (len(frame_values) // 8)
        sx, sy, width, height, ox, oy, lw, lh = frame_values[frame * 8:frame * 8 + 8]
        result["actions"].append(dict(order=action["order"], action=action["binding"], target=action["target"],
                                     sample=dict(requestedMilliseconds=milliseconds, periodMillisecondsPosition=position,
                                                 keyIndex=key, nextKeyIndex=key, values=[value], fixedPointValues=[value << 16]),
                                     frame=dict(index=frame, sourceX=sx, sourceY=sy, width=width, height=height,
                                                offsetX=ox, offsetY=oy, logicalWidth=lw, logicalHeight=lh, empty=width == 0 or height == 0)))
        overrides[(action["target"]["memberIndex"], action["target"]["nodeIndex"])] = frame
    return result, overrides


def golden(first, output):
    report, readers = resolved(first, return_readers=True)
    model = inspect(readers); rows = []; cache = {}
    output.mkdir(parents=True, exist_ok=True)
    for clock in model["clocks"]:
        member = clock["memberIndex"]
        times = {-2147483648, -1, 0, 2147483647}
        bindings = {(action["table"]["memberIndex"], action["table"]["nodeIndex"]) for action in clock["actions"]}
        for table in model["tables"]:
            if (table["binding"]["memberIndex"], table["binding"]["nodeIndex"]) in bindings:
                times.update(table["keyMilliseconds"]); times.add(table["periodMilliseconds"])
        root = readers[member].roots[0]; fields = Renderer.fields(root)
        viewport = [fields[name]["value"] for name in ("m.ab", "m.bI", "m.bB", "m.aQ")]
        for time in sorted(times):
            sampled, overrides = sample(readers, model, member, time)
            identity = member, tuple(overrides.items())
            if identity not in cache:
                renderer = Renderer(readers, viewport[2], viewport[3], viewport[:2], overrides); renderer.draw(root)
                scene = dict(root=binding(root), viewport=viewport, placements=renderer.placements, draws=renderer.draws)
                name = f"member_{member:03}_view_{len(cache):02}.png"
                renderer.image.save(output / name)
                cache[identity] = dict(rgbaSha256=digest(renderer.image.tobytes()), metadataSha256=scene_digest(scene), png=name)
            rows.append(dict(memberIndex=member, milliseconds=time, sample=sampled, **cache[identity]))
    return dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                model=model, samples=rows, uniqueViews=len(cache))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variants", type=Path); parser.add_argument("output", type=Path)
    parser.add_argument("--images", type=Path, default=Path("TestOutput/thaw-timed-scene-reference"))
    args = parser.parse_args(); rows = []
    for prefix in ("0548febde51e", "1330e9a8a317"):
        rows.append(golden(next(args.variants.glob(prefix + "*/Contents/game.0")), args.images / prefix))
    args.output.write_text(json.dumps(rows, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(dict(profiles=len(rows), samples=sum(len(row["samples"]) for row in rows), uniqueViews=sum(row["uniqueViews"] for row in rows))))

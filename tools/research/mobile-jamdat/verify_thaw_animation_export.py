"""Verify actual thaw-animation CLI tables, original graphs, pose metadata and pixels.

The independent reference parses source bytes and renders with Pillow, without
executing game classes. Custom signed times select the audited integer step
tables; no artificial frame rate is used. --run-cli accepts an isolated built DLL.
"""
import argparse
import copy
import json
import subprocess
from pathlib import Path

from PIL import Image

from inspect_thaw_graph import members, digest
from resolve_thaw_graph import resolved
from thaw_animation_goldens import expected
from verify_thaw_export import source_hashes, node_manifest


def select_poses(reference, sequence_index, milliseconds):
    if milliseconds is None:
        return [item for item in reference["poses"] if sequence_index is None or item["pose"]["sequenceIndex"] == sequence_index]
    model = reference["animation"]
    tables = {(item["binding"]["memberIndex"], item["binding"]["nodeIndex"]): item for item in model["tables"]}
    result = []
    for sequence in model["skaterSequences"]:
        if sequence_index is not None and sequence["index"] != sequence_index:
            continue
        table = tables[(sequence["table"]["memberIndex"], sequence["table"]["nodeIndex"])]
        assert table["interpolation"] == 0 and table["fractionalBits"] == 0
        position = milliseconds % table["periodMilliseconds"] if table["periodMilliseconds"] else milliseconds
        key = max((index for index, time in enumerate(table["keyMilliseconds"]) if time <= position), default=-1)
        if key == -1:
            key = len(table["keyMilliseconds"]) - 1 if table["periodMilliseconds"] else 0
        for positive in (False, True):
            item = copy.deepcopy(next(item for item in reference["poses"] if item["pose"]["sequenceIndex"] == sequence["index"]
                                      and item["pose"]["positiveDirection"] == positive and item["ordinal"] == key))
            item["ordinal"] = 0
            item["pose"]["requestedMilliseconds"] = milliseconds
            item["pose"]["periodMillisecondsPosition"] = position
            result.append(item)
    return result


def verify(first, output, cli=None, sequence_index=None, milliseconds=None):
    first, output = first.resolve(), output.resolve()
    before = source_hashes(first.parent)
    run = None
    if cli is not None:
        command = ["dotnet", str(cli.resolve()), "thaw-animation", str(first), "-o", str(output)]
        if sequence_index is not None:
            command += ["--sequence-index", str(sequence_index)]
        if milliseconds is not None:
            command += ["--milliseconds", str(milliseconds)]
        process = subprocess.run(command, text=True, capture_output=True, timeout=600)
        run = dict(exitCode=process.returncode, stdout=process.stdout, stderr=process.stderr)
        assert process.returncode == 0, run
    reference = expected(first, output.parent / (output.name + "-independent"))
    joined, entries = members(first)
    report, readers = resolved(first, return_readers=True)
    actual = json.loads((output / "animation.json").read_text(encoding="utf-8"))
    assert set(actual) == {"source", "joinedSha256", "profile", "loaderSha256", "callerSha256", "languageCode", "resourceKeys",
                           "sequenceIndex", "milliseconds", "originals", "animation", "poses", "limitations"}
    assert Path(actual["source"]).resolve() == first
    assert actual["joinedSha256"] == reference["joinedSha256"] and actual["profile"] == reference["profile"]
    assert actual["loaderSha256"] == reference["loaderSha256"] and actual["callerSha256"] == reference["callerSha256"]
    assert actual["languageCode"] == 7 and actual["resourceKeys"] == report["resourceKeys"]
    assert actual["sequenceIndex"] == sequence_index and actual["milliseconds"] == milliseconds
    assert actual["animation"] == reference["animation"], "complete tables, actions, banks, channels and root metadata"
    assert "no FPS" in actual["limitations"] and "Runtime effect visibility" in actual["limitations"]
    files = {"animation.json"}
    for index, (offset, raw) in enumerate(entries):
        reader = readers[index]; header = reader.header
        raw_name, graph_name = f"original/member_{index:03}.bin", f"original/member_{index:03}.json"
        original = dict(memberIndex=index, offset=offset, size=len(raw), sha256=digest(raw), originalFile=raw_name, graphFile=graph_name)
        assert actual["originals"][index] == original
        assert (output / raw_name).read_bytes() == raw
        references = [dict(item, memberIndex=item.get("memberIndex") if item["scope"] == "external" else None) for item in reader.references]
        graph = dict(rawFlag=header["flag"], dependencyMetadata=header["dependencyMetadata"], declaredRoots=header["roots"],
                     declaredNodes=header["nodes"], dataOffset=header["dataOffset"], parsedEndOffset=reader.position,
                     complete=True, unsupportedReason=None, roots=[root["index"] if root else None for root in reader.roots],
                     rootMemberIndices=[root["memberIndex"] if root and root["memberIndex"] != index else None for root in reader.roots],
                     externalTables=report["members"][index]["externalTables"],
                     nodes=[node_manifest(node, index, True) for node in reader.nodes], references=references)
        assert json.loads((output / graph_name).read_text(encoding="utf-8")) == graph, (index, "complete original graph")
        files.update((raw_name, graph_name))
    assert len(actual["originals"]) == len(entries)
    poses = select_poses(reference, sequence_index, milliseconds)
    assert len(actual["poses"]) == len(poses)
    for item, value in zip(poses, actual["poses"]):
        pose = item["pose"]
        name = f"poses/sequence_{pose['sequenceIndex']:02}/direction_{int(pose['positiveDirection'])}/pose_{item['ordinal']:03}.png"
        assert value == dict(ordinal=item["ordinal"], png=name, rgbaSha256=item["rgbaSha256"], pose=pose), name
        image = Image.open(output / name).convert("RGBA")
        assert image.size == (pose["width"], pose["height"]) and digest(image.tobytes()) == item["rgbaSha256"], name
        files.add(name)
    actual_files = {path.relative_to(output).as_posix() for path in output.rglob("*") if path.is_file()}
    assert actual_files == files, (actual_files - files, files - actual_files)
    after = source_hashes(first.parent)
    assert before == after, "source fingerprint changed"
    return dict(profile=report["profile"], originalMembers=len(entries), tables=len(reference["animation"]["tables"]),
                actions=len(reference["animation"]["actions"]), poses=len(poses), files=len(files),
                sequenceIndex=sequence_index, milliseconds=milliseconds, sourceFilesUnchanged=len(before), run=run,
                allFieldsAndPixelsMatched=True, callerSha256=reference["callerSha256"], joinedSha256=reference["joinedSha256"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--run-cli", type=Path)
    parser.add_argument("--sequence-index", type=int)
    parser.add_argument("--milliseconds", type=int)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    result = verify(args.game_zero, args.output, args.run_cli, args.sequence_index, args.milliseconds)
    if args.report:
        args.report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(result))

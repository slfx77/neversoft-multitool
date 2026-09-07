"""Verify thaw-graph exports against independently parsed original members.

No Java code executes. With --run-cli, invoke the specified already-built CLI
and fingerprint all source companions before/after. Otherwise only read files.
Checks every manifest field, allocation/reference order, raw payload, PNG byte,
PIL RGBA hash, member boundary, output name and MIDI chunk boundary. Prints JSON.
"""
import argparse
import json
from pathlib import Path
import struct
import subprocess

from PIL import Image
from inspect_thaw_graph import Reader, digest, members
from resolve_thaw_graph import resolved


def midi_tracks(data):
    if not data.startswith(b"MThd"):
        return None
    assert len(data) >= 14
    size, kind, count, division = struct.unpack_from(">IHHH", data, 4)
    assert size == 6 and kind <= 2 and count > 0 and division != 0
    assert kind != 0 or count == 1
    position, lengths = 14, []
    for _ in range(count):
        assert data[position:position + 4] == b"MTrk"
        length = int.from_bytes(data[position + 4:position + 8], "big")
        position += 8
        assert position + length <= len(data)
        lengths.append(length)
        position += length
    assert position == len(data)
    return dict(format=kind, tracks=count, division=division, trackBytes=lengths)


def node_manifest(node, member, member_fields):
    data, png = node.get("data"), node.get("png")
    payload_kind = None
    if data is not None:
        if node["type"] == 3:
            payload_kind = "palette RGB and CRC"
        elif node["type"] == 17:
            payload_kind = "byte string"
        elif node["type"] == 12:
            payload_kind = "SMF MIDI" if midi_tracks(data) else "media bytes"
        else:
            raise AssertionError(node["type"])
    fields = [dict(field) for field in node.get("nativeFields", [])]
    if member_fields:
        for field in fields:
            owner = field.get("memberIndex")
            field["memberIndex"] = owner if owner != member else None
    result = dict(index=node["index"], type=node["type"], offset=node["offset"],
                endOffset=node.get("endOffset"), parsed="endOffset" in node,
                scalarValue=node.get("value"), integerValues=node.get("values"),
                payloadKind=payload_kind, payloadSha256=digest(data) if data is not None else None,
                payloadLength=len(data) if data is not None else 0,
                paletteNode=node.get("paletteNode"), templateNode=node.get("templateSource"),
                rawRetainTemplate=node.get("rawRetainTemplate"),
                width=node.get("width", 0), height=node.get("height", 0),
                pngSha256=digest(png) if png is not None else None, rgbaSha256=node.get("rgbaSha256"),
                nativeFields=fields)
    if member_fields:
        for name in ("paletteMemberIndex", "templateMemberIndex"):
            owner = node.get(name)
            result[name] = owner if owner != member else None
    return result


def source_hashes(directory):
    return {file.name: digest(file.read_bytes()) for file in sorted(directory.iterdir()) if file.is_file()}


def verify(first, output, cli=None, resolve=False, language=7):
    first, output = first.resolve(), output.resolve()
    before = source_hashes(first.parent)
    run = None
    if cli is not None:
        arguments = ["dotnet", str(cli.resolve()), "thaw-graph", str(first), "-o", str(output)]
        if resolve:
            arguments += ["--resolve", "--language-code", str(language)]
        process = subprocess.run(arguments, text=True, capture_output=True, timeout=600)
        run = dict(exitCode=process.returncode, stdout=process.stdout, stderr=process.stderr)
        assert process.returncode == 0, run
    joined, entries = members(first)
    resolution, readers = resolved(first, language, return_readers=True) if resolve else (None, None)
    bundle = json.loads((output / "bundle.json").read_text(encoding="utf-8"))
    expected_bundle_keys = {"source", "joinedSha256", "joinedBytes", "members", "limitations"}
    if "profile" in bundle or resolve:
        expected_bundle_keys.update(("profile", "loaderSha256", "languageCode", "resourceKeys"))
        assert bundle["profile"] == (resolution["profile"] if resolve else None)
        assert bundle["loaderSha256"] == (resolution["classSha256"] if resolve else None)
        assert bundle["languageCode"] == (language if resolve else None)
        assert bundle["resourceKeys"] == (resolution["resourceKeys"] if resolve else None)
    assert set(bundle) == expected_bundle_keys
    assert Path(bundle["source"]).resolve() == first
    assert bundle["joinedSha256"] == digest(joined) and bundle["joinedBytes"] == len(joined)
    assert "partial engine support" in bundle["limitations"]
    assert len(bundle["members"]) == len(entries)
    expected_files, results, complete_count, png_count, midi_count = {"bundle.json"}, [], 0, 0, 0
    for index, (offset, raw) in enumerate(entries):
        reader, complete, reason = readers[index] if resolve else Reader(raw, extended=True), True, None
        try:
            if not resolve:
                reader.graph()
        except NotImplementedError:
            complete = False
            last = reader.references[-1]
            if last["scope"] == "new":
                node = reader.allocations[-1]
                reason = f"Object type {node['type']} at member offset {node['offset']} is not decoded yet."
            else:
                reason = f"Reference tag {last['tag']} at offset {last['offset']} requires the caller's external object tables."
        header = reader.header
        directory = f"member_{index:03}"
        summary = dict(index=index, offset=offset, size=len(raw), sha256=digest(raw), complete=complete,
                       unsupportedReason=reason, declaredRoots=header["roots"], declaredNodes=header["nodes"],
                       originalFile=f"{directory}/original.bin", graphFile=f"{directory}/graph.json")
        assert bundle["members"][index] == summary, (index, "bundle member")
        manifest = json.loads((output / summary["graphFile"]).read_text(encoding="utf-8"))
        assert set(manifest) == {"member", "graph", "nodeFiles", "limitations"}
        assert manifest["member"] == summary
        assert "Dependency metadata is not resolved member identity" in manifest["limitations"]
        member_fields = "rootMemberIndices" in manifest["graph"]
        assert not resolve or member_fields
        references = [dict(reference) for reference in reader.references]
        if member_fields:
            for reference in references:
                reference["memberIndex"] = reference.get("memberIndex") if reference["scope"] == "external" else None
        expected = dict(rawFlag=header["flag"], dependencyMetadata=header["dependencyMetadata"],
                        declaredRoots=header["roots"], declaredNodes=header["nodes"], dataOffset=header["dataOffset"],
                        parsedEndOffset=reader.position, complete=complete, unsupportedReason=reason,
                        roots=[item["index"] if item else None for item in reader.roots],
                        nodes=[node_manifest(node, index, member_fields) for node in reader.allocations], references=references)
        if member_fields:
            expected["rootMemberIndices"] = [root["memberIndex"] if root and root.get("memberIndex", index) != index else None for root in reader.roots]
            expected["externalTables"] = resolution["members"][index]["externalTables"] if resolve else []
        assert manifest["graph"] == expected, (index, "graph fields", manifest["graph"], expected)
        expected_files.update((summary["graphFile"], summary["originalFile"]))
        assert (output / summary["originalFile"]).read_bytes() == raw
        node_files, images, media = {}, [], []
        if complete:
            complete_count += 1
            for node in reader.nodes:
                payload, extension = node.get("png"), ".png"
                if payload is None:
                    payload = node.get("data")
                    extension = ".mid" if payload is not None and node["type"] == 12 and midi_tracks(payload) else ".bin"
                if payload is None:
                    continue
                name = f"node_{node['index']:05}{extension}"
                node_files[str(node["index"])] = name
                path = output / directory / name
                expected_files.add(f"{directory}/{name}")
                assert path.read_bytes() == payload, (index, name, "output bytes")
                if extension == ".png":
                    image = Image.open(path).convert("RGBA")
                    assert image.size == (node["width"], node["height"])
                    assert digest(image.tobytes()) == node["rgbaSha256"]
                    images.append(dict(node=node["index"], pngSha256=digest(payload), rgbaSha256=node["rgbaSha256"]))
                    png_count += 1
                elif extension == ".mid":
                    media.append(dict(node=node["index"], sha256=digest(payload), **midi_tracks(payload)))
                    midi_count += 1
        assert manifest["nodeFiles"] == node_files
        results.append(dict(index=index, complete=complete, nodes=len(reader.allocations),
                            references=len(reader.references), images=images, midi=media))
    actual_files = {path.relative_to(output).as_posix() for path in output.rglob("*") if path.is_file()}
    assert actual_files == expected_files, ("output names", actual_files ^ expected_files)
    after = source_hashes(first.parent)
    assert before == after, "Source companion fingerprints changed"
    return dict(source=str(first), output=str(output), joinedSha256=digest(joined), members=len(entries),
                completeGraphs=complete_count, pngImages=png_count, midiPayloads=midi_count,
                outputFiles=len(expected_files), sourceFiles=len(before), sourceHashes=before,
                sourceHashesUnchanged=True, resolved=resolve, languageCode=language if resolve else None,
                cli=run, verifiedMembers=results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--run-cli", type=Path, help="Already-built CLI DLL; do not compile")
    parser.add_argument("--resolve", action="store_true")
    parser.add_argument("--language-code", type=int, choices=range(3, 9), default=7)
    args = parser.parse_args()
    print(json.dumps(verify(args.game_zero, args.output, args.run_cli, args.resolve, args.language_code), indent=2))

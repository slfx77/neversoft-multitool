#!/usr/bin/env python3
"""Compare real CLI outfits/boards to original native table, pixels and Q30 poses.

Runs only the multitool with --run. The 226 static exports exercise all 36 full
outfits with board 0 and all 190 boards with outfit 0. Six animated exports use
both alternate-part outfits, board 189, and the first/middle/last rider clips.
No game code is executed. Independent references come from original resources.
"""
import argparse
import base64
import json
from pathlib import Path
import struct
import subprocess

import numpy as np
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource
from inspect_zodiac_model_poses import model_payloads, BANK_SHA, ARM_SHA
from validate_zodiac_pose_export import sha, hawk_rgba, validate


def selected_faces(data, outfit):
    groups, metadata = {}, []
    at, vertex_base = 0x4C, 0
    for part, count in enumerate(data[20:24]):
        alternate = part == outfit["alternate_part"]
        start = 0xB80 if alternate else at
        indices = []
        for index in range(count):
            offset = start + index * 12
            raw = data[offset:offset + 12]
            if not outfit["face_mask"] & (1 << raw[11]):
                continue
            indices.append(index)
            if alternate:
                assert max(raw[:3]) < 20
            groups.setdefault(raw[10], []).append((
                np.frombuffer(raw[:3], dtype=np.uint8).astype(int) + vertex_base,
                np.frombuffer(raw[4:10], dtype=np.uint8).reshape(3, 2).astype(np.float32) / 256))
            metadata.append({"part": part, "partFaceIndex": index,
                             "sourceOffset": offset, "alternate": alternate, "flag": raw[11]})
        assert indices == outfit["visible_face_indices"][part]
        at += count * 12
        vertex_base += data[16 + part]
    assert len(metadata) == outfit["visible_faces"]
    return groups, metadata


def check_part(actual, expected, arm):
    assert actual["part"] == expected["part"] and actual["name"] == expected["name"]
    assert actual["recordOffset"] == expected["offset"]
    raw = struct.unpack_from("<3I", arm, expected["offset"])
    assert raw == (expected["part"], expected["art"]["offset"], expected["palette"]["offset"])
    for role in ("art", "palette"):
        descriptor = expected[role]
        words = struct.unpack_from("<4I", arm, descriptor["offset"])
        assert list(words) == descriptor["raw_words"] and words[2:] == (0, 0)
        assert actual[role + "DescriptorOffset"] == descriptor["offset"]
        assert actual[role + "LabelIndex"] == descriptor["label_index"] == words[0]
        assert actual["stored" + role.title() + "Offset"] == words[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--audit", type=Path, default=Path("output/mobile-zodiac-outfits.json"))
    parser.add_argument("--reference", type=Path, default=Path("output/mobile-zodiac-model-pose-reference"))
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-outfit-smoke"))
    parser.add_argument("--dll", type=Path)
    parser.add_argument("--run", action="store_true")
    parser.add_argument("--fps", type=float, default=37)
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    archive = next(contents.rglob("THSL.dat"))
    prc = next(contents.rglob("*.prc"))
    original_hashes = {path: sha(path.read_bytes()) for path in (archive, prc)}
    arm, _, _ = arm_resource(prc.read_bytes())
    audit = json.loads(args.audit.read_text())
    resources = {name: decode_lvc(raw)[0] for name, _, raw in lvc_members(contents)
                 if name in ("modldata.lvc", "textures.lvc")}
    assert sha(arm) == ARM_SHA == audit["arm_sha256"]
    assert sha(resources["modldata.lvc"]) == BANK_SHA
    assert sha(resources["textures.lvc"]) == audit["texture_bank_sha256"]
    models = [data for _, _, data in model_payloads(resources["modldata.lvc"]) ]
    data = models[0]
    outfits = audit["groups"][8]["records"]
    boards = audit["boards"]
    assert len(outfits) == 36 and len(boards) == 190
    count = sum(data[16:20])
    ordinary = np.fromfile(args.reference / "model_00_positions_q30.bin", dtype="<i8").reshape(-1, count, 3)
    alternate = np.fromfile(args.reference / "model_00_alternate2_positions_q30.bin", dtype="<i8").reshape(-1, count, 3)
    jobs = [(f"outfit_{index:02}", index, 0, None) for index in range(36)]
    jobs += [(f"board_{index:03}", 0, index, None) for index in range(190)]
    jobs += [(f"outfit_{index:02}_clip_{clip:03}", index, 189, clip)
             for index in (28, 29) for clip in (0, 101, 201)]
    if args.run:
        assert args.dll and args.dll.is_file()
        args.output.mkdir(parents=True, exist_ok=True)
        for name, outfit, board, clip in jobs:
            command = ["dotnet", str(args.dll), "zodiac-model", str(archive), "--index", "0",
                       "-o", str(args.output / name)]
            # The first invocation deliberately exercises the actual CLI defaults.
            if name != "outfit_00":
                command += ["--outfit", str(outfit), "--board", str(board)]
            if clip is not None:
                command += ["--clip", str(clip), "--fps", str(args.fps)]
            result = subprocess.run(command, capture_output=True, text=True)
            (args.output / (name + ".log")).write_text(result.stdout + result.stderr)
            assert result.returncode == 0, (name, result.stdout, result.stderr)
            print("exported", name, flush=True)
    records, headers = [], 0
    for name, outfit_index, board_index, clip in jobs:
        outfit, board = outfits[outfit_index], boards[board_index]
        assert struct.unpack_from("<9I", arm, outfit["offset"]) == tuple(outfit["raw_words"])
        selection = [(part["part"], part["name"]) for part in outfit["base_parts"]] + [(5, board["name"])]
        texture = hawk_rgba(resources["textures.lvc"], selection)
        if clip is None:
            key = "page_with_board0_rgba_sha256" if name.startswith("outfit") else "page_with_outfit0_rgba_sha256"
            assert sha(texture) == (outfit if name.startswith("outfit") else board)[key]
        faces, face_metadata = selected_faces(data, outfit)
        reference = alternate if outfit["alternate_part"] is not None else ordinary
        if clip is None:
            reference = reference[:1]
        folder = args.output / name
        filename = "model_00.glb" if clip is None else f"model_00_anim_{clip:03}.glb"
        result = validate(folder / filename, 0, clip, data, reference, texture, args.fps, faces)
        result.update(outfit=outfit_index, board=board_index, face_mask=outfit["face_mask"],
                      alternate_part=outfit["alternate_part"], texture_rgba_sha256=sha(texture))
        assert result["triangles"] == len(face_metadata)
        manifest = json.loads((folder / "zodiac-model-manifest.json").read_text())
        assert manifest["schemaVersion"] == 3 and manifest["nativePoseArmSha256"] == ARM_SHA
        assert manifest["sourceSha256"] == original_hashes[archive]
        assert manifest["modelBankSha256"] == BANK_SHA
        assert manifest["textureBankSha256"] == audit["texture_bank_sha256"]
        selected = manifest["nativeAppearance"]
        assert selected["armSha256"] == ARM_SHA
        assert selected["outfitIndex"] == outfit_index and selected["boardIndex"] == board_index
        assert selected["outfitRecordOffset"] == outfit["offset"]
        assert selected["outfitRawWords"] == outfit["raw_words"]
        assert selected["faceMask"] == outfit["face_mask"]
        assert selected.get("alternatePart") == outfit["alternate_part"]
        assert (selected["boardOwnerIndex"], selected["boardLocalIndex"]) == divmod(board_index, 10)
        assert selected["selectedFaces"] == face_metadata
        expected_parts = outfit["base_parts"] + [board]
        assert len(selected["parts"]) == len(expected_parts)
        for actual, expected in zip(selected["parts"], expected_parts):
            check_part(actual, expected, arm)
        if outfit["alternate_part"] is not None:
            assert selected["alternateVertexOffset"] == 0xD60
            assert selected["alternateFaceOffset"] == 0xB80
            assert selected["alternateReferencedVertices"] == 20
        if clip is not None:
            assert manifest["animationTicksPerSecond"] == args.fps
        for row in manifest["models"]:
            source = models[row["index"]]
            stride, pose = struct.unpack_from("<I", source, 4)[0], struct.unpack_from("<I", source, 36)[0]
            expected = b"".join(source[pose + frame * stride:pose + frame * stride + 4]
                                for frame in range(row["poseFrames"]))
            assert base64.b64decode(row["rawFrameHeaders"]) == expected
            assert row["sha256"] == sha(source)
            assert row["nativePoseApplied"] == row["exported"] == (row["index"] == 0)
            if row["index"] == 0:
                assert row["selectedFaces"] == len(face_metadata)
            headers += row["poseFrames"]
        assert (folder / "model_00.s3d").read_bytes() == data
        records.append(result)
        print("verified", name, result["triangles"], result["maximum_position_error"], flush=True)
    assert all(sha(path.read_bytes()) == expected for path, expected in original_hashes.items())
    summary = {"exports": len(records), "static_selections": 226, "animated_selections": 6,
               "source_frame_headers": headers, "triangles": sum(row["triangles"] for row in records),
               "posed_triangle_corners": sum(row["posed_triangle_corners"] for row in records),
               "maximum_position_error": max(row["maximum_position_error"] for row in records),
               "images": sum(row["images"] for row in records), "originals_unchanged": True,
               "arm_sha256": ARM_SHA, "records": records}
    (args.output / "validation.json").write_text(json.dumps(summary, indent=2) + "\n")
    print(json.dumps({key: value for key, value in summary.items() if key != "records"}, indent=2))


if __name__ == "__main__":
    main()

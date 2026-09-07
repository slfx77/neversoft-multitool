#!/usr/bin/env python3
"""Audit Zodiac's native outfit/board table bindings and alternate face selection.

Reads only original resources; no game execution. Record meanings are limited
to directly traced consumers. Text IDs/unlock words are retained without names.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct

from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource
from inspect_zodiac_model_poses import model_payloads
from validate_zodiac_pose_export import hawk_rgba


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--json", type=Path, default=Path("output/mobile-zodiac-outfits.json"))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob("*.prc")).read_bytes())
    resources = {name: decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name in ("modldata.lvc", "textures.lvc")}
    textures = resources["textures.lvc"]
    model = next(data for index, _, data in model_payloads(resources["modldata.lvc"]) if index == 0)
    count = (struct.unpack_from("<I", textures, 52)[0] - 4) // 52
    labels = [(textures[at:at + 48].split(b"\0")[0].decode(), struct.unpack_from("<I", textures, at + 48)[0])
              for at in range(4, 4 + count * 52, 52)]
    u32 = lambda at: struct.unpack_from("<I", arm, at)[0]
    descriptors = {}

    def descriptor(at):
        assert at != 0 and at % 4 == 0 and at + 16 <= len(arm)
        row = struct.unpack_from("<4I", arm, at)
        index, stored_offset = row[:2]
        assert index < len(labels) - 1 and row[2:] == (0, 0), (hex(at), row)
        # 0x62D0C discards descriptor words1..3, then resolves word0 through
        # the live 52-byte texture directory. Several stored offsets are stale.
        offset = labels[index][1]
        end = labels[index + 1][1]
        result = {"offset": at, "raw_words": row, "label_index": index, "label": labels[index][0],
                  "bank_offset": offset, "stored_offset_is_stale": stored_offset != offset, "bank_bytes": end - offset,
                  "sha256": hashlib.sha256(textures[offset:end]).hexdigest()}
        descriptors[at] = result
        return result

    def part_record(at):
        row = struct.unpack_from("<3I", arm, at)
        assert row[0] <= 11
        art, palette = descriptor(row[1]), descriptor(row[2])
        assert art["label_index"] == palette["label_index"] + 1
        assert art["label"].removesuffix("_comp_bin_start") == palette["label"].removesuffix("_pal_start")
        stream = textures[art["bank_offset"]:art["bank_offset"] + art["bank_bytes"]]
        return {"offset": at, "part": row[0], "raw_words": row,
                "name": art["label"].removesuffix("_comp_bin_start"), "art": art, "palette": palette,
                "codec": stream[0], "decoded_bytes": int.from_bytes(stream[1:4], "little")}

    def parts(at):
        result = []
        while at:
            assert len(result) < 16 and at + 12 <= len(arm)
            if arm[at] == 7:
                assert arm[at:at + 12] == b"\x07" + bytes(11)
                break
            result.append(part_record(at))
            at += 12
        return result

    faces = []; cursor = 0x4C
    for part, amount in enumerate(model[20:24]):
        faces.append([model[cursor + i * 12:cursor + (i + 1) * 12] for i in range(amount)])
        cursor += amount * 12
    extra = [model[cursor + i * 12:cursor + (i + 1) * 12] for i in range(28)]
    groups = []
    for group in range(9):
        start = u32(0xA0D30 + group * 4)
        records = []
        while True:
            at = start + len(records) * 36
            row = struct.unpack_from("<9I", arm, at)
            if row[0] == 0xFFFFFFFF:
                break
            assert len(records) < 256 and row[3] < 256
            base, overlay = parts(row[1]), parts(row[2])
            alternate = None if row[4] == 0xFFFFFFFF else row[4]
            assert alternate is None or alternate == 2
            selected = [extra if part == alternate else rows for part, rows in enumerate(faces)]
            visible = [[i for i, record in enumerate(rows) if row[3] & (1 << record[11])]
                       for rows in selected]
            records.append({"index": len(records), "offset": at, "raw_words": row,
                            "face_mask": row[3], "alternate_part": alternate,
                            "base_parts": base, "overlay_parts": overlay,
                            "visible_face_indices": visible, "visible_faces": sum(map(len, visible))})
        groups.append({"group": group, "offset": start, "records": records, "sentinel_offset": at})
    board_start = u32(0x57F98)
    boards = [{"owner_index": owner, "board_index": board, **part_record(board_start + (owner * 10 + board) * 12)}
              for owner in range(19) for board in range(10)]
    assert all(row["part"] == 5 and row["codec"] == 0x30 for row in boards)
    preset = groups[8]["records"][0]
    assert [row["name"] for row in preset["base_parts"]] == ["hawk_body", "hawk_shirt01", "hawk_shorts01", "hawk_shoes01"]
    assert preset["face_mask"] == 0xC5 and preset["visible_faces"] == 212
    for row in groups[8]["records"]:
        selection = [(part["part"], part["name"]) for part in row["base_parts"]] + [(5, boards[0]["name"])]
        row["page_with_board0_rgba_sha256"] = hashlib.sha256(hawk_rgba(textures, selection)).hexdigest()
    for row in boards:
        selection = [(part["part"], part["name"]) for part in preset["base_parts"]] + [(5, row["name"])]
        row["page_with_outfit0_rgba_sha256"] = hashlib.sha256(hawk_rgba(textures, selection)).hexdigest()
    result = {"arm_sha256": hashlib.sha256(arm).hexdigest(), "texture_bank_sha256": hashlib.sha256(textures).hexdigest(),
              "directory_offset": 0xA0D30, "board_directory_offset": board_start,
              "groups": groups, "boards": boards, "referenced_texture_descriptors": len(descriptors),
              "face_flag_counts": [dict(Counter(row[11] for row in rows)) for rows in faces],
              "extra_face_flag_counts": dict(Counter(row[11] for row in extra)),
              "extra_vertex_offset": struct.unpack_from("<I", model, 72)[0], "extra_faces_offset": cursor}
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps({"groups": len(groups), "records": sum(len(g["records"]) for g in groups),
                      "full_outfits": len(groups[8]["records"]), "boards": len(boards),
                      "full_outfit_overlays": sum(len(r["overlay_parts"]) for r in groups[8]["records"]),
                      "alternate_full_outfits": [r["index"] for r in groups[8]["records"] if r["alternate_part"] is not None],
                      "referenced_texture_descriptors": len(descriptors), "json": str(args.json)}, indent=2))


if __name__ == "__main__":
    main()

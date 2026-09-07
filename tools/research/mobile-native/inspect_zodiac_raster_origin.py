#!/usr/bin/env python3
"""Bounded static Zodiac rider raster-origin and matrix-scale evidence; no game execution."""
import argparse
import hashlib
import json
from pathlib import Path
import struct

import capstone
import numpy as np
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource
from inspect_zodiac_model_poses import model_payloads, native_matrix, Q


def veneer(arm, start):
    assert arm[start:start + 12] == bytes.fromhex("04c09fe50cc08fe01cff2fe1")
    return (start + 12 + struct.unpack_from("<i", arm, start + 12)[0]) & 0xffffffff


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("output/mobile-zodiac-raster-origin"))
    parser.add_argument("--census", action="store_true", help="Independently inspect all frames at four explicit cardinal orientations")
    args = parser.parse_args()
    arm, _, _ = arm_resource(next(zodiac_contents(Path("Sample/Builds/mobile-catalog.json")).rglob("*.prc")).read_bytes())
    assert veneer(arm, 0x5830) == 0x8EF05
    assert veneer(arm, 0x7E858) == 0x8814D
    assert veneer(arm, 0x5FDAC) == 0x8EDFD
    ranges = [("level_selects_64_logical_raster", 0x55E8, 0x55F0, False),
              ("raster_mode_setter", 0x8EF04, 0x8EF34, True),
              ("native_projection_matrix_constructor", 0x8F2AC, 0x8F2DE, True),
              ("rider_orientation_copy_and_adjustments", 0x5FDBC, 0x5FF9C, False),
              ("native_matrix_multiply", 0x3D5C, 0x3E6C, False),
              ("frame_anchor_to_raster_origin", 0x7E1F0, 0x7E414, False),
              ("body_vertex_raster_projection", 0x7F89C, 0x7F99C, False),
              ("rigid_vertex_raster_projection", 0x7E648, 0x7E810, False),
              ("projected_face_winding_and_depth", 0x7F648, 0x7F85C, False),
              ("mode_dependent_raster_shifts", 0x7F9A0, 0x7F9F4, False),
              ("raster_origin_accessors", 0x154A4, 0x154E4, False),
              ("actor_visual_position", 0x6002C, 0x60124, False),
              ("rider_screen_position", 0x5FC08, 0x5FC60, False),
              ("scrolled_image_projection", 0x11C94, 0x11D40, False)]
    args.output.mkdir(parents=True, exist_ok=True)
    evidence = []
    for name, start, end, thumb in ranges:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_THUMB if thumb else capstone.CS_MODE_ARM)
        text = "\n".join(f"{i.address:08x} {i.mnemonic} {i.op_str}" for i in decoder.disasm(arm[start:end], start))
        (args.output / (name + ".txt")).write_text(text + "\n")
        evidence.append({"name": name, "offset": start, "end": end, "thumb": thumb,
                         "sha256": hashlib.sha256(arm[start:end]).hexdigest()})
    result = {"arm_sha256": hashlib.sha256(arm).hexdigest(), "code": evidence,
              "constructor_projection_q30": [[-1073741824, 1073741824, 0], [536870912, 536870912, -1073741824], [-1073741824, -1073741824, 0]],
              "orientation_storage": "actor+0x34..0x54 copied to model+0x110..0x130, followed by explicit state-dependent rotation adjustments",
              "model_matrix_product": "projection(model+0x134) times adjusted orientation(model+0x110), signed 64-bit sums shifted right 30",
              "raster_matrix": "product shifted right 8 before body/anchor projection",
              "normal_raster_mode": "level loader passes 0: logical centre 32, vertex XY shift 24; alternate mode uses centre64/shift23",
              "origin_bytes": "model+0x68/+0x69 = signed-byte(32 - ((raster_matrix row dot signed frame anchor) >> 24))",
              "body_vertex_pixels": "signed origin byte + ((raster_matrix row dot signed source vertex) >> 24), stored as bytes",
              "final_top_left": "projected actor visual position minus signed origin bytes",
              "remaining": "Rigid-part projection rounding, native raster clipping/pixel fill and initial authored actor placements need separate closure. No gameplay cadence is inferred."}
    (args.output / "evidence.json").write_text(json.dumps(result, indent=2) + "\n")
    if args.census:
        result["census"] = census(arm)
        (args.output / "census.json").write_text(json.dumps(result["census"], indent=2) + "\n")
    print(json.dumps({key: value for key, value in result.items() if key != "code"}, indent=2))


def census(arm):
    contents = zodiac_contents(Path("Sample/Builds/mobile-catalog.json"))
    bank = next(decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name == "modldata.lvc")
    table = struct.unpack_from("<1025i", arm, 0x91194)
    camera = np.array([[-Q, Q, 0], [Q // 2, Q // 2, -Q], [-Q, -Q, 0]], dtype=np.int64)
    rotations = [np.array(rows, dtype=np.int64) * Q for rows in (
        [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[0, -1, 0], [1, 0, 0], [0, 0, 1]],
        [[-1, 0, 0], [0, -1, 0], [0, 0, 1]], [[0, 1, 0], [-1, 0, 0], [0, 0, 1]])]
    rows = []
    for index, _, data in model_payloads(bank):
        words = struct.unpack_from("<19I", data)
        counts, face_counts = data[16:20], data[20:24]
        frames = (words[6] - words[9]) // words[1]
        for alternate in ([None, 2] if index == 0 else [None]):
            mask = 0xD5 if alternate is not None else 0xC5 if index == 0 else 255
            selected = []
            face_at = words[8]
            for part, count in enumerate(face_counts):
                extra_faces = words[8] + sum(face_counts) * 12
                face_bytes = data[extra_faces:extra_faces + 28 * 12] if alternate == part else data[face_at:face_at + count * 12]
                refs = sorted({value for start in range(0, len(face_bytes), 12)
                               if mask & (1 << face_bytes[start + 11])
                               for value in face_bytes[start:start + 3]})
                selected.append(refs)
                face_at += count * 12
            for orientation, rotation in enumerate(rotations):
                raster = ((camera @ rotation) >> 30) >> 8
                minimum = np.array([999, 999, 999]); maximum = -minimum
                outside_frames, outside_corners, separate_floor_differences = 0, 0, 0
                first_outside = None
                for frame in range(frames):
                    base = words[9] + frame * words[1]
                    anchor = np.array(struct.unpack_from("<3b", data, base), dtype=np.int64)
                    origin = (32 - ((raster @ anchor).astype(np.int32).astype(np.int64) >> 24)).astype(np.int8).astype(np.int64)
                    frame_points = []
                    for part, count in enumerate(counts):
                        if not selected[part]:
                            continue
                        static = words[10 + part]
                        vertex_at = words[18] if alternate == part else static if static else base + words[14 + part]
                        vertices = np.frombuffer(data[vertex_at:vertex_at + count * 3], dtype=np.int8).astype(np.int64).reshape(-1, 3)[selected[part]]
                        if static:
                            tx, ty, tz, _, packed = struct.unpack_from("<3bBI", data, base + words[14 + part])
                            part_rotation = native_matrix(packed, table)
                            combined = (raster @ part_rotation) >> 30
                            translation = np.array([tx, ty, tz], dtype=np.int64)
                            offset = (origin + ((raster @ translation).astype(np.int32).astype(np.int64) >> 24)).astype(np.int8).astype(np.int64)
                            points = ((vertices @ combined.T).astype(np.int32).astype(np.int64) >> 24) + offset
                            # Floating full-pose projection conflates two distinct native floor operations.
                            combined_unrounded = (vertices @ part_rotation.T / Q + translation) @ raster.T / (1 << 24)
                            collapsed = np.floor(combined_unrounded).astype(np.int64) + origin
                            separate_floor_differences += int(np.count_nonzero(points != collapsed))
                        else:
                            points = ((vertices @ raster.T).astype(np.int32).astype(np.int64) >> 24) + origin
                        points = points.astype(np.int8).astype(np.int64)
                        frame_points.append(points)
                    points = np.concatenate(frame_points)
                    minimum = np.minimum(minimum, points.min(axis=0)); maximum = np.maximum(maximum, points.max(axis=0))
                    outside = int(np.count_nonzero(np.any((points[:, :2] < 0) | (points[:, :2] >= 64), axis=1)))
                    outside_corners += outside
                    if outside:
                        outside_frames += 1
                        if first_outside is None: first_outside = {"frame": frame, "anchor": anchor.tolist(), "origin": origin.tolist(), "outside_vertices": outside}
                rows.append({"model": index, "alternate_part": alternate, "face_mask": mask,
                             "explicit_cardinal_orientation": orientation, "frames": frames,
                             "raster_minimum": minimum.tolist(), "raster_maximum": maximum.tolist(),
                             "frames_with_vertices_outside_64": outside_frames, "outside_referenced_vertices": outside_corners,
                             "rigid_component_differences_from_combined_floor": separate_floor_differences,
                             "first_outside": first_outside})
                print("raster census", index, alternate, orientation, "outside", outside_frames, "separate-floor differences", separate_floor_differences, flush=True)
    return {"orientation_policy": "Four explicit cardinal matrices are analysis inputs, not inferred authored startup states", "rows": rows}


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Static N-Gage scene/TRG inspection. Reads original data; never runs the game."""

import argparse
import collections
import hashlib
import json
import struct
import zlib
from pathlib import Path

import inspect_native
import inspect_native_video


def u16(data, offset):
    return struct.unpack_from("<H", data, offset)[0]


def u32(data, offset):
    return struct.unpack_from("<I", data, offset)[0]


def load():
    catalog_path = Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json"
    catalog = json.loads(catalog_path.read_text(encoding="utf-8-sig"))
    variant = next(v for v in catalog["variants"] if v.get("title", {}).get("id") == "thps-ngage"
                   and v["status"] == "imported")
    root = catalog_path.parent / variant["outputPath"] / "Contents"
    exe_path = next(root.rglob("tonyhawk.exe"))
    exe = exe_path.read_bytes()
    native = zlib.decompress(exe[u32(exe, len(exe) - 4):-4], 31)
    assert hashlib.sha256(native).hexdigest() == "aaff134ecd7321edd2fd080bb66877f525409f99b6ab5088f761114472c4746e"
    layout = inspect_native_video.read_lxce(native)
    archive_path = next(root.rglob("game_data.dz"))
    archive = archive_path.read_bytes()
    info = inspect_native.inspect_dtrz(archive_path, True)
    members = {entry["name"]: zlib.decompress(archive[entry["deflate_offset"]:
                entry["offset"] + entry["encoded_size"]], -15) for entry in info["entries"]}
    return native, layout, members


def rails(name, data):
    assert data[:4] == b"_TRG"
    count = u32(data, 8)
    offsets = list(struct.unpack_from(f"<{count}I", data, 12)) + [len(data)]
    rows = []
    for index, (start, end) in enumerate(zip(offsets, offsets[1:])):
        kind = u16(data, start)
        if kind not in (10, 11):
            continue
        link_count = u16(data, start + 2)
        links = list(struct.unpack_from(f"<{link_count}H", data, start + 4))
        position = (start + 4 + link_count * 2 + 3) & ~3
        assert position + 14 <= end
        rows.append({"index": index, "offset": start, "bytes": end - start,
                     "type": kind, "links": links,
                     "position_offset": position,
                     "position": list(struct.unpack_from("<3i", data, position)),
                     "terrain": u16(data, position + 12),
                     "tail": data[position + 14:end].hex()})
    return {"name": name, "sha256": hashlib.sha256(data).hexdigest(), "bytes": len(data),
            "version_word": u32(data, 4), "node_count": count, "rail_count": len(rows),
            "tail_census": [{"type": kind, "tail_bytes": tail, "count": number}
                            for (kind, tail), number in sorted(collections.Counter(
                                (r["type"], len(r["tail"]) // 2) for r in rows).items())],
            "rails": rows}


def node_ranges(data):
    count = u32(data, 8)
    offsets = list(struct.unpack_from(f"<{count}I", data, 12)) + [len(data)]
    return [(i, start, end, u16(data, start)) for i, (start, end) in enumerate(zip(offsets, offsets[1:]))]


def boot_nodes(data):
    """Strict framing for the exact command subset in this corpus's boot nodes."""
    result = []
    for index, start, end, kind in node_ranges(data):
        if kind not in (4, 15):
            continue
        at, commands = start + 2, []
        while at + 2 <= end:
            opcode_at, opcode = at, u16(data, at)
            at += 2
            if opcode == 0xFFFF:
                assert at == end
                break
            if opcode in (0x7E, 0x8C, 0x8E, 0xB2):
                stop = data.index(0, at, end)
                operands = [data[at:stop].decode("ascii")]
                at = (stop + 2) & ~1
            else:
                width = {0x93: 1, 0x97: 1, 0x9D: 1, 0xC8: 2}[opcode]
                assert at + width * 2 <= end
                operands = list(struct.unpack_from(f"<{width}H", data, at))
                at += width * 2
            commands.append({"offset": opcode_at, "opcode": opcode, "operands": operands})
        else:
            raise ValueError("Boot commands lack a bounded terminator")
        banks = [c["operands"][0] for c in commands if c["opcode"] == 0x8E]
        result.append({"index": index, "type": kind, "offset": start, "bytes": end - start,
                       "commands": commands, "selected_bank": banks[-1] if banks else None})
    return result


def missing_platforms(members):
    result = []
    for name, indices in (("SkHan_T.trg", [299]), ("SkWare_T.trg", [126, 127, 129, 130, 133, 134, 135, 136])):
        data = members[name]
        nodes = node_ranges(data)
        incoming = collections.defaultdict(list)
        for index, start, end, kind in nodes:
            if kind in (1, 7): count_at = start + 6
            elif kind == 5: count_at = start + 4
            elif kind in (2, 3, 6, 8, 9, 10, 11, 12, 14, 1000, 1001): count_at = start + 2
            elif kind == 13:
                incoming[u16(data, start + 2)].append(index)
                continue
            else: continue
            count = u16(data, count_at)
            assert count_at + 2 + count * 2 <= end
            for target in struct.unpack_from(f"<{count}H", data, count_at + 2):
                incoming[target].append(index)
        for index in indices:
            _, start, end, kind = nodes[index]
            assert kind == 1 and u16(data, start + 2) == 402
            count = u16(data, start + 6)
            flags_at = start + 8 + count * 2
            flags_end = data.index(255, flags_at, end)
            flags = list(data[flags_at:flags_end])
            position = (flags_end + 4) & ~3
            script = position + 18
            assert u16(data, script) == 0x4105 and u16(data, script + 2) == 0x212F
            hash_at = (script + 7) & ~3
            checksum = u32(data, hash_at)
            assert u16(data, hash_at + 4) == 0x4309 and u16(data, hash_at + 8) == 0x4100
            assert hash_at + 10 == end
            psx_hits = [n for n, d in members.items() if n.lower().endswith(".psx") and struct.pack("<I", checksum) in d]
            # A negative scan is conservative: even a non-instruction occurrence
            # would be reported. It does not claim to interpret computed targets.
            pulse = struct.pack("<HH", 0x42B4, index)
            explicit_pulse_occurrences = [at for at in range(0, len(data) - 3, 2) if data[at:at + 4] == pulse]
            result.append({"file": name, "index": index, "offset": start, "bytes": end - start,
                           "node_sha256": hashlib.sha256(data[start:end]).hexdigest(),
                           "flags": flags, "startup_create": 1 in flags,
                           "model_checksum": f"{checksum:08X}", "model_checksum_offset": hash_at,
                           "psx_hash_byte_occurrences": psx_hits, "incoming_nodes": incoming[index],
                           "aligned_explicit_pulse_occurrences": explicit_pulse_occurrences,
                           "later_creation_scope": "No ordinary incoming node links or explicit 42B4 immediate target; computed/native targets are not inferred."})
    return result


def runtime_evidence(native, layout):
    bias = layout["segments"][0]["virtual_address"] - layout["segments"][0]["offset"]
    windows = [("node offset rebasing", 0x4B305C, 0x4B30A4),
               ("AUTOEXEC2 player/mode condition and AUTOEXEC fallback", 0x4B31C4, 0x4B3288),
               ("SetObjFile selected name and region", 0x4B45C4, 0x4B45EC),
               ("flag membership scan", 0x4B32C8, 0x4B32F8),
               ("initial BADDY creation gate", 0x4B5188, 0x4B51C8),
               ("common rail node position and returned post-position pointer", 0x4B546C, 0x4B54C0),
               ("rail component flags read", 0x496734, 0x496764),
               ("BackgroundCreate command allocation and constructor call", 0x4B4728, 0x4B4770),
               ("background constructor and list attachment", 0x40E908, 0x40E9AC),
               ("native camera-rotation-only background draw", 0x456870, 0x456A04),
               ("SetSkyColor command", 0x4B47C8, 0x4B47E8),
               ("native RGB backdrop update", 0x42C808, 0x42C89C)]
    return [{"purpose": name, "address": start, "file_offset": start - bias,
             "bytes": end - start, "hex": native[start - bias:end - bias].hex(),
             "sha256": hashlib.sha256(native[start - bias:end - bias]).hexdigest()}
            for name, start, end in windows]


def sky_bindings(native, layout, members):
    """Close the no-BackgroundCreate claim from original bounded link fields."""
    code, data = layout["segments"][:2]
    bias = code["virtual_address"] - code["offset"]
    constructor, head = 0x40E908, 0x4D4004
    calls = []
    for at in range(code["offset"], code["offset"] + code["size"], 4):
        word = u32(native, at)
        if word & 0x0E000000 != 0x0A000000:
            continue
        relative = word & 0xFFFFFF
        if relative & 0x800000:
            relative -= 1 << 24
        if at + bias + 8 + relative * 4 == constructor:
            calls.append(at + bias)
    pointers = {constructor: [], head: []}
    for segment in (code, data):
        for at in range(segment["offset"], segment["offset"] + segment["size"], 4):
            value = u32(native, at)
            if value in pointers:
                pointers[value].append(at - segment["offset"] + segment["virtual_address"])
    head_at = head - data["virtual_address"] + data["offset"]
    assert u32(native, head_at) == 0
    assert calls == [0x4B4768] and not pointers[constructor]
    assert pointers[head] == [0x40E8A4, 0x40E8F4, 0x40E99C, 0x40E9FC,
                              0x44EF38, 0x45D364, 0x45D58C]
    occurrences, sources = [], []
    for name, payload in sorted(members.items()):
        if not name.lower().endswith(".trg"):
            continue
        nodes = node_ranges(payload)
        sources.append({"name": name, "sha256": hashlib.sha256(payload).hexdigest()})
        for at in range(0, len(payload) - 1, 2):
            if u16(payload, at) != 0xAB:
                continue
            index, start, end, kind = next(node for node in nodes if node[1] <= at < node[2])
            # Every occurrence is in the common counted link array, never in
            # an executable command stream. There are no header/table hits.
            assert kind in (6, 8, 10, 12)
            count = u16(payload, start + 2)
            assert start + 4 <= at < start + 4 + count * 2 <= end
            occurrences.append({"file": name, "node": index, "node_type": kind,
                                "offset": at, "link_index": (at - start - 4) // 2,
                                "link_value": 171})
    assert len(sources) == 13 and len(occurrences) == 15
    return {"constructor": constructor, "constructor_direct_branches": calls,
            "constructor_stored_pointers": pointers[constructor],
            "background_head": head, "background_head_file_offset": head_at,
            "background_head_initial_value": 0, "background_head_literal_references": pointers[head],
            "raw_00ab_occurrences": occurrences, "trigger_identities": sources,
            "authored_background_create_commands": 0,
            "scope": "Supplied revision; all aligned opcode occurrences are bounded link fields. "
                     "No geometric camera-lock or ordering is inferred from mesh shape."}


def ps1_comparison():
    root = Path(__file__).resolve().parents[3] / "Sample/Builds"
    rows = []
    for build in ("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)",
                  "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)"):
        files = sorted((root / build / "CD").glob("*.trg"))
        census, sources = collections.Counter(), []
        for path in files:
            item = rails(path.name, path.read_bytes())
            for row in item["tail_census"]:
                census[(item["version_word"], row["type"], row["tail_bytes"]) ] += row["count"]
            sources.append({k: item[k] for k in ("name", "bytes", "sha256", "rail_count")})
        excluded = []
        for path in sorted((root / build).rglob("*.trg")):
            if path.parent == root / build / "CD":
                continue
            item = rails(path.name, path.read_bytes())
            excluded.append({"path": path.relative_to(root / build).as_posix(),
                             **{k: item[k] for k in ("bytes", "sha256", "rail_count", "tail_census")}})
        rows.append({"build": build, "scope": "Original main-game CD directory, top level",
                     "files": sources, "excluded_trgs_outside_main_cd": excluded,
                     "tail_census": [{"version_word": v, "type": t, "tail_bytes": b, "count": n}
                                     for (v, t, b), n in sorted(census.items())]})
    return rows


def validate_cli(directory, triggers):
    matched, raw = 0, []
    for source in triggers:
        output = directory / (Path(source["name"]).stem + ".json")
        document = json.loads(output.read_text(encoding="utf-8-sig"))
        assert document["nodeCount"] == source["node_count"]
        assert len(document["nodes"]) == source["node_count"]
        for record in source["rails"]:
            node = document["nodes"][record["index"]]
            assert node["offset"] == record["offset"] and node["typeId"] == record["type"]
            assert node["links"] == record["links"] and node["terrainType"] == record["terrain"]
            assert [node["position"][axis] for axis in "xyz"] == [v / 4096 for v in record["position"]]
            assert not node.get("rawHex")
            matched += 1
        raw.extend({"file": source["name"], "index": n["index"], "raw_hex": n["rawHex"]}
                   for n in document["nodes"] if n.get("rawHex"))
    assert matched == 3922
    assert raw == [{"file": "SkPh_t.trg", "index": i, "raw_hex": "FFFF"} for i in (733, 863)]
    return {"directory": str(directory), "matched_rails": matched, "remaining_raw_nodes": raw}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", type=Path)
    parser.add_argument("--validate-trg", type=Path, help="Compare an actual trg CLI output directory to original rails")
    parser.add_argument("--disassemble", nargs=2, type=lambda v: int(v, 0), metavar=("START", "END"))
    args = parser.parse_args()
    native, layout, members = load()
    if args.disassemble:
        import capstone
        start, end = args.disassemble
        code = layout["segments"][0]
        bias = code["virtual_address"] - code["offset"]
        assert code["virtual_address"] <= start < end <= code["virtual_address"] + code["size"]
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
        decoder.skipdata = True
        for ins in decoder.disasm(native[start - bias:end - bias], start):
            print(f"{ins.address:08x} {ins.mnemonic:8s} {ins.op_str}")
        return
    result = {"native_sha256": hashlib.sha256(native).hexdigest(), "native_layout": layout,
              "runtime_evidence": runtime_evidence(native, layout),
              "sky_bindings": sky_bindings(native, layout, members),
              "boot_selection": {"players_global": 0x6611E0, "mode_global": 0x4D7274,
                                 "autoexec2_condition": "players == 2 && mode != 10 && AUTOEXEC2 exists",
                                 "current_bank_name_global": 0x4DD3D8, "current_region_global": 0xA63964},
              "missing_platforms": missing_platforms(members),
              "ps1_comparison": ps1_comparison(),
              "triggers": [{**rails(name, data), "boot_nodes": boot_nodes(data)} for name, data in sorted(members.items())
                           if name.lower().endswith(".trg")]}
    if args.validate_trg:
        result["cli_validation"] = validate_cli(args.validate_trg, result["triggers"])
    text = json.dumps(result, indent=2) + "\n"
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(text, encoding="utf-8")
    else:
        print(text, end="")


if __name__ == "__main__":
    main()

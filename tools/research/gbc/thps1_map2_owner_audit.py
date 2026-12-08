"""Read-only THPS1 static map-2 owner audit; no original execution, emulator or build.

The output distinguishes a closed set of explicit source callers from unproved
indirect dispatch or mutable pointer producers. It does not infer unused data.
"""
from __future__ import annotations

from collections import Counter
import argparse
import csv
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, ROOT, SHA256, sha, source
from thps12_graphics import thps1_metatile_maps

OUTPUT = ROOT / "TestOutput/gbc-thps1-map2-owner-audit-01"


def find(rom, pattern):
    return [at for at in range(len(rom) - len(pattern) + 1) if rom[at:at + len(pattern)] == pattern]


def physical(bank, address):
    return address if bank == 0 else bank * 16384 + address - 0x4000


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=OUTPUT)
    args = parser.parse_args()
    assert not args.output.exists(), "Preserve existing audit outputs"
    rom = ROM_PATH.read_bytes()
    mtime = ROM_PATH.stat().st_mtime_ns
    assert sha(rom) == SHA256
    graphics_path = ROOT / "TestOutput/gbc-thps12-graphics/graphics.json"
    graphics = json.loads(graphics_path.read_bytes())["games"]["thps1"]
    maps = thps1_metatile_maps(rom)["records"]
    map2 = maps[2]
    assert map2["raw"] == "0000403f00403e02"
    assert (map2["width_tiles"], map2["height_tiles"]) == (20, 18)
    assert max(map2["metatile_indices"]) == 40

    # Every full-ROM CD351D/C3351D occurrence is a verified instruction site.
    # Three sites have multiple literal LD DE arms; four select bounded arrays.
    literal = {
        0x1E50: [0x212C], 0x1F1F: [0x20CB], 0x24FF: [0x2508], 0x2530: [0x2796], 0x25F1: [0x25FA],
        0x14109: [0x4401], 0x16B59: [0x6EBF], 0x16C22: [0x7903], 0x16C96: [0x6EF2],
        0x1897A: [0x4D21], 0x189A0: [0x4DC6], 0x18EB3: [0x5106], 0x19231: [0x53CD],
        0x19345: [0x5542], 0x1958B: [0x564C], 0x19742: [0x5767], 0x19C43: [0x5EC2],
        0x19F98: [0x5FC2], 0x1A286: [0x62A3], 0x1A2E1: [0x630E],
        0x1A556: [0x65C9, 0x65F2, 0x661B], 0x1A570: [0x671E],
        0x1A7E3: [0x69AD, 0x698A, 0x6938, 0x6961], 0x1A81C: [0x6C08],
        0x1AD5C: [0x6DBF], 0x1AD8A: [0x6DEE, 0x6DE4], 0x1ADAB: [0x6DF6]
    }
    arrays = {0x2129: (0, 0x2234, 5), 0x18A76: (6, 0x4E04, 4),
              0x19339: (6, 0x544C, 5), 0x1962E: (6, 0x56AC, 3)}
    calls = find(rom, bytes.fromhex("cd351d"))
    jumps = find(rom, bytes.fromhex("c3351d"))
    assert len(calls) == 29 and len(jumps) == 2
    assert set(calls + jumps) == set(literal) | set(arrays)
    sites, roots = [], set()
    for at in sorted(literal):
        bank = at // 16384
        arms = []
        for target in literal[at]:
            pattern = b"\x11" + target.to_bytes(2, "little")
            matches = [position for position in range(at - 32, at) if rom[position:position + 3] == pattern]
            assert len(matches) == 1, (at, target, matches)
            arms.append(dict(offset=matches[0], target=target, hex=pattern.hex()))
            roots.add((bank if target >= 0x4000 else 0, target))
        sites.append(dict(offset=at, bank=bank, kind="literalArms", arms=arms))
    for at, (bank, address, count) in arrays.items():
        table = source(rom, bank, address, count * 2)
        raw = rom[table["romOffset"]:table["romEndExclusive"]]
        targets = [int.from_bytes(raw[i:i + 2], "little") for i in range(0, len(raw), 2)]
        roots.update((bank, target) for target in targets)
        sites.append(dict(offset=at, bank=bank, kind="boundedPointerTable", table=table, targets=targets))
    retained_roots = {(script["bank"], script["address"]) for script in graphics["display_scripts"]}
    level_roots = {(0, 0x223E + 28 * index) for index in range(5)}
    assert roots == retained_roots | level_roots and len(roots) == 50
    events = [event for script in graphics["display_scripts"] for event in script["events"]]
    assert not any("stop" in event for event in events)
    static_maps = sorted({event["args"][0] for event in events if event["opcode"] == 16 and event["args"][3] != 1})
    assert 2 not in static_maps
    for _, address in level_roots:
        raw = rom[address:address + 28]
        assert raw[:6] == bytes.fromhex("24be2124d721") and raw[11:14] == bytes.fromhex("243521")
        assert raw[-4:] == bytes.fromhex("24ca2200")
        assert bytes.fromhex("1002") not in raw

    af1_calls = find(rom, bytes.fromhex("cdf10a"))
    af5_calls = find(rom, bytes.fromhex("cdf50a"))
    assert af1_calls == [0x1C42, 0x1793E, 0x19152, 0x197A5, 0x19EF3, 0x19FF0,
                         0x1A336, 0x1A648, 0x1A9DA, 0x1AC33]
    assert af5_calls == [0x1C34, 0x144CB]
    native_domains = {
        0x1793E: [27, 28], 0x19152: [24], 0x197A5: [40], 0x19EF3: [39], 0x19FF0: [48],
        0x1A336: [49], 0x1A648: [41, 42], 0x1A9DA: [43, 44], 0x1AC33: [47]
    }
    owner_contexts = graphics["owner_selector_contexts"]
    assert len(owner_contexts) == 103 and all(row["mapIndex"] != 2 for row in owner_contexts)
    mode_counts, snapshots, traces = Counter(), [], []
    for directory in sorted((ROOT / "TestOutput/gbc-bizhawk").glob("thps1-*")):
        for path in sorted(directory.glob("*_wram.bin")):
            raw = path.read_bytes()
            mode, map_index = raw[0x1D8:0x1DA]
            mode_counts[(mode, map_index)] += 1
            assert not (mode in (0, 2) and map_index == 2), path
            snapshots.append(dict(path=path.relative_to(ROOT).as_posix(), sha256=sha(raw), mode=mode, mapIndex=map_index))
        trace = directory / "trace.tsv"
        if trace.exists():
            rows = list(csv.DictReader(trace.read_text().splitlines(), delimiter="\t"))
            matches = [row for row in rows if int(row.get("PC", "0"), 16) in (0x0AF1, 0x0AF5, 0x0B34, 0x0B9A, 0x1C29)]
            traces.append(dict(path=trace.relative_to(ROOT).as_posix(), sha256=sha(trace.read_bytes()),
                               rows=len(rows), staticHelperBoundaries=len(matches)))
    evidence = [("modeAndMapWriter", 0, 0x0AF1, 0x54), ("mapOpcodeHandler", 0, 0x1C22, 0x25),
                ("staticLoader", 0, 0x0B9A, 0x10F), ("dmgSelector", 0, 0x24F5, 0x13),
                ("dmgScriptMap21", 0, 0x2508, 0x17), ("levelMapSelector", 0, 0x2135, 0x19),
                ("levelMapIds", 0, 0x220C, 5), ("indirectCallbacks", 0, 0x1CEE, 0x30)]
    source_evidence = []
    for name, bank, address, size in evidence:
        row = source(rom, bank, address, size)
        source_evidence.append(dict(role=name, **row, sourceHex=rom[row["romOffset"]:row["romEndExclusive"]].hex()))
    report = dict(schemaVersion=1, romSha256=SHA256, policy=__doc__, graphicsReportSha256=sha(graphics_path.read_bytes()),
                  descriptor=source(rom, 7, 0x4362, 8), map=source(rom, 63, 0x4000, 180),
                  dictionaryRequiredPrefix=source(rom, 62, 0x4000, 328),
                  tileIndicesSha256=map2["tiles_sha256"], attributesSha256=map2["attributes_sha256"],
                  distinctReferencedTiles=len(set(bytes.fromhex(map2["tile_indices_hex"]))),
                  explicitScriptStartSites=sites, uniqueScriptRoots=50, retainedStaticScriptRoots=45,
                  additionalLevelScriptRoots=sorted(address for _, address in level_roots),
                  staticLiteralMapIds=static_maps, af1CallSites=af1_calls, af5CallSites=af5_calls,
                  nativeStaticMapDomains={hex(key): value for key, value in native_domains.items()},
                  boundStaticContexts=103, boundStaticMapIds=sorted({row["mapIndex"] for row in owner_contexts}),
                  snapshotModeCounts=[dict(mode=mode, mapIndex=index, count=count) for (mode, index), count in sorted(mode_counts.items())],
                  snapshots=snapshots, traces=traces, sourceEvidence=source_evidence,
                  staticMap2SnapshotCount=0, originalCalls=0, nativeBoundaryCalls=0,
                  conclusion="No map2 selection in the closed explicit script/native/correlated owner set. Raw-only status remains correct; unclassified indirect dispatch/mutable map or script producers prevent cartridge-wide unreachability or unused claims.")
    assert sha(ROM_PATH.read_bytes()) == SHA256 and ROM_PATH.stat().st_mtime_ns == mtime
    args.output.mkdir(parents=True)
    (args.output / ".keep").touch()
    (args.output / "audit.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(explicitScriptStartSites=len(sites), uniqueScriptRoots=len(roots), snapshots=len(snapshots),
                         boundStaticContexts=103, staticMap2Snapshots=0, status="PASS; map2 remains raw-only")))


if __name__ == "__main__":
    main()

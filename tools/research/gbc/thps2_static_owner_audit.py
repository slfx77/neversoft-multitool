"""Read-only THPS2 unresolved static-map selector audit; no original execution.

Preserves the explicit caller closure, dormant map3/4 controller, raw source
owners and retained observations. Does not classify unbound data as unused or
promote the dormant controller's arithmetic reads to animation assets.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import sys

sys.dont_write_bytecode = True
import thps2_screens as screens
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA256 = screens.SHA256
ROM = gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
WANTED = [1, 3, 4, 5, 6, 9, 14, 20]


def sha(data):
    return hashlib.sha256(data).hexdigest()


def find(rom, pattern):
    out, start = [], 0
    while (start := rom.find(pattern, start)) >= 0:
        out.append(start)
        start += 1
    return out


def source(rom, offset, size):
    assert size > 0 and offset // 0x4000 == (offset + size - 1) // 0x4000
    raw = rom[offset:offset + size]
    assert len(raw) == size
    bank = offset // 0x4000
    return dict(bank=bank, address=offset if bank == 0 else 0x4000 + offset % 0x4000,
                romOffset=offset, bytes=size, sha256=sha(raw), sourceHex=raw.hex())


def absolute_refs(rom, target):
    rows = []
    for opcode in [0xCD, 0xC3, 0xC2, 0xCA, 0xD2, 0xDA, 0xC4, 0xCC, 0xD4, 0xDC]:
        for at in find(rom, bytes([opcode]) + target.to_bytes(2, "little")):
            rows.append(dict(offset=at, opcode=opcode, source=source(rom, at, 3)))
    return sorted(rows, key=lambda row: row["offset"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps2-static-owner-audit-01")
    args = parser.parse_args()
    assert not args.output.exists(), "Preserve existing audit output"
    rom = ROM.read_bytes()
    original_mtime = ROM.stat().st_mtime_ns
    assert sha(rom) == SHA256
    retained_path = ROOT / "TestOutput/gbc-thps2-screens/screens.json"
    retained_bytes = retained_path.read_bytes()
    retained = json.loads(retained_bytes)
    scripts = retained["display_scripts"]
    assert scripts == screens.display_scripts(rom)
    assert len(scripts) == 35 and not any("stop" in event for row in scripts for event in row["events"])

    script_sites = absolute_refs(rom, 0x190A)
    assert len(script_sites) == 32
    roots = set()
    for row in script_sites:
        at = row["offset"]
        if at == 0x1E41:
            row.update(kind="twoBoundedLevelScriptArrays", selector=source(rom, 0x1E28, 0x1C),
                       tables=[source(rom, 0x1E44, 6), source(rom, 0x1E4A, 8)])
            targets = [int.from_bytes(rom[p:p + 2], "little") for p in range(0x1E44, 0x1E52, 2)]
            row["targets"] = targets
            roots.update((0, address) for address in targets)
        else:
            assert rom[at - 3] == 0x11
            address = int.from_bytes(rom[at - 2:at], "little")
            bank = at // 0x4000 if address >= 0x4000 else 0
            roots.add((bank, address))
            row.update(kind="literalDE", selection=source(rom, at - 3, 6), targetBank=bank, targetAddress=address)
    assert roots == {(row["bank"], row["address"]) for row in scripts}
    literal_maps = sorted({event["args"][0] for row in scripts for event in row["events"]
                           if event["opcode"] == 16 and event["args"][3] != 1})
    assert set(literal_maps) & set(WANTED) == {3, 4}
    native_domains = {0x1A9E5: [19], 0x1AE51: [18], 0x1B467: list(range(21, 28)),
                      0x11ED3: list(range(33, 41))}
    callers = {hex(target): absolute_refs(rom, target) for target in [0xA12, 0xA16, 0xA19, 0xA43]}
    assert [row["offset"] for row in callers["0xa12"]] == [0x1813, 0x1A9E5, 0x1AE51, 0x1B467]
    assert [row["offset"] for row in callers["0xa16"]] == [0x1805, 0x11ED3]
    assert [row["offset"] for row in callers["0xa19"]] == [0x180E, 0x1CBF]
    assert callers["0xa43"] == []

    # Source-selected main state 9 explicitly skips the adjacent old starter.
    dispatch = [int.from_bytes(rom[at:at + 2], "little") for at in range(0x1FC4, 0x1FDA, 2)]
    assert dispatch == [0x1FDA, 0x1FDB, 0x1FF2, 0x2027, 0x202B, 0x2036, 0x2044, 0x204C, 0x205D, 0x2082, 0x209F]
    assert rom[0x2082:0x2088] == bytes.fromhex("3e06ea6bc2c9")
    dormant_word_matches = find(rom, bytes.fromhex("8820"))
    assert not [at for at in dormant_word_matches if at < 0x1C000]
    assert absolute_refs(rom, 0x2088) == []
    assert find(rom, bytes.fromhex("ea3ac6")) == [0x208A, 0xC822, 0xC83E]
    assert find(rom, bytes.fromhex("ea3bc6")) == [0x208E]
    assert rom[0xC81A:0xC820] == bytes.fromhex("11864acd0a19")
    dormant_script = next(row for row in scripts if row["bank"] == 3 and row["address"] == 0x4A86)
    assert [(event["offset"], event["args"]) for event in dormant_script["events"] if event["opcode"] == 16] == [
        (0xCA93, [3, 0, 0, 0]), (0xCA9B, [4, 1, 0, 0])]

    # This is only the controller's bounded arithmetic domain. No source data
    # ownership as an actual animation is inferred from these derived windows.
    assert rom[0xCA77:0xCA86] == bytes.fromhex("0040e05600000008000f8070646024")
    frames = []
    for index in range(36):
        half = rom[0xC9B7 + index]
        base = int.from_bytes(rom[0xCA77 + half * 2:0xCA79 + half * 2], "little")
        bank = rom[0xCA84] + rom[0xCA17 + index]
        assert half == index % 2 and bank == 0x60 + index // 2
        at = bank * 0x4000 + base - 0x4000
        frames.append(dict(index=index, bank=bank, address=base, selectedMap=4 if index % 2 == 0 else 3,
                           readWindow=source(rom, at, 0x16E0),
                           policy="Dormant arithmetic read window, not a validated animation frame"))
    # Confirm a concrete collision with independently proved non-animation data.
    overlap = frames[22]
    assert (overlap["bank"], overlap["address"]) == (107, 0x4000)
    assert bytes.fromhex(overlap["readWindow"]["sourceHex"])[:64] == bytes.fromhex("db00") * 32

    maps = screens.static_maps(rom)["records"]
    raw_maps = []
    for index in WANTED:
        row = maps[index]
        tiles, attrs = bytes.fromhex(row["tile_indices_hex"]), bytes.fromhex(row["attributes_hex"])
        raw_maps.append(dict(index=index, descriptor=source(rom, row["offset"], 8),
            map=source(rom, row["map_source_offset"], row["map_source_size"]),
            dictionaryRequiredPrefix=source(rom, row["block_source_offset"], row["referenced_metatile_prefix_size"]),
            widthTiles=row["width_tiles"], heightTiles=row["height_tiles"],
            tileIndicesSha256=sha(tiles), attributesSha256=sha(attrs),
            distinctTileIds=len(set(tiles)), distinctAttributes=sorted(set(attrs)),
            selectorStatus="dormantController" if index in (3, 4) else "notInClosedExplicitOwnerSet"))

    observations, traces, counts = [], [], Counter()
    for folder in sorted((ROOT / "TestOutput/gbc-bizhawk").glob("thps2-*")):
        for path in sorted(folder.glob("*_wram.bin")):
            raw = path.read_bytes()
            mode, index = raw[0x176:0x178]
            counts[(mode, index)] += 1
            assert not (mode in (0, 2) and index in WANTED), path
            assert raw[0x63A] == 0, path
            observations.append(dict(path=path.relative_to(ROOT).as_posix(), sha256=sha(raw),
                                     mode=mode, mapIndex=index, animationState=raw[0x63A], animationSelector=raw[0x63B]))
        trace = folder / "trace.tsv"
        if trace.exists():
            rows = list(csv.DictReader(trace.read_text().splitlines(), delimiter="\t"))
            matches = [row for row in rows if int(row.get("PC", "0"), 16) in [0xA12, 0xA16, 0xA43, 0xAA9, 0x1805, 0x1813]]
            traces.append(dict(path=trace.relative_to(ROOT).as_posix(), sha256=sha(trace.read_bytes()),
                               rows=len(rows), staticHelperBoundaries=len(matches)))
    spans = [("mapWriterAndLoader", 0xA12, 0x101), ("scriptMapHandler", 0x17F4, 0x24),
             ("scriptStart", 0x190A, 0x14), ("mainStateDispatch", 0x1FC0, 0x1A),
             ("postLogoTransition", 0x2036, 0xE), ("state9Bypass", 0x2082, 6),
             ("dormantStarterAndWait", 0x2088, 0x22), ("mainAnimationTick", 0x319, 6),
             ("animationController", 0xC800, 0x1B7), ("halfAddressSelection", 0xC9B7, 36),
             ("relativeBankSelection", 0xCA17, 36), ("sourceAddressUploadCountAndSelectorTables", 0xCA77, 15),
             ("dormantMapScriptAndCallbacks", 0xCA86, 0x66), ("attributeCopier", 0x13EF, 0x48),
             ("paletteCopier", 0x1289, 0x11)]
    evidence = [dict(role=name, **source(rom, offset, size)) for name, offset, size in spans]
    report = dict(schemaVersion=1, policy=__doc__, romSha256=SHA256,
        retainedScreenReportSha256=sha(retained_bytes), rawMaps=raw_maps,
        explicitScriptStartSites=script_sites, uniqueScriptRoots=len(roots), staticLiteralMapIds=literal_maps,
        mapEntryCallers=callers, nativeStaticMapDomains={hex(key): value for key, value in native_domains.items()},
        dormantMapScript=dormant_script, mainStateTargets=dispatch, dormantFrameArithmetic=frames,
        dormantStarterAbsoluteCallOrJumpSites=[], dormantStarterRawWordMatches=dormant_word_matches,
        sourceEvidence=evidence, sourceCodeExecutionCalls=0, nativeHelperCalls=0,
        snapshots=observations, traces=traces,
        snapshotModeCounts=[dict(mode=mode, mapIndex=index, count=count) for (mode, index), count in sorted(counts.items())],
        conclusion="Maps1/5/6/9/14/20 have no selector in the explicit owner closure. Maps3/4 belong to a dormant controller whose main-state entry is bypassed and whose hypothetical source windows overlap other owned assets. All eight remain raw-only; no cartridge-wide unreachability or new video claim.")
    assert sha(ROM.read_bytes()) == SHA256 and ROM.stat().st_mtime_ns == original_mtime
    assert retained_path.read_bytes() == retained_bytes
    args.output.mkdir(parents=True)
    (args.output / "audit.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    code_spans = [(name, offset, size) for name, offset, size in spans if name not in
                  ["mainStateDispatch", "halfAddressSelection", "relativeBankSelection", "sourceAddressUploadCountAndSelectorTables", "dormantMapScriptAndCallbacks"]]
    lines = []
    for name, offset, size in code_spans:
        lines.append(name)
        end = offset + size
        while offset < end:
            if offset == 0xC804:
                lines.append("00C804..00C809: three inline RST00 dispatch pointers (data)")
                offset = 0xC80A
                continue
            instruction = screens.graphics.gbc_disasm.decode(rom, offset)
            lines.append(instruction.text())
            offset += instruction.size
        lines.append("")
    (args.output / "source.txt").write_text("\n".join(lines), encoding="utf-8")
    print(json.dumps(dict(status="PASS; all eight maps remain raw-only", explicitScriptStarts=len(script_sites),
                         scriptRoots=len(roots), dormantMapIds=[3, 4], snapshots=len(observations),
                         observedUnresolvedStaticMaps=0, reportBytes=(args.output / "audit.json").stat().st_size,
                         reportSha256=sha((args.output / "audit.json").read_bytes()))))


if __name__ == "__main__":
    main()

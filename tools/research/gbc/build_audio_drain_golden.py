"""Build portable sequencer fixtures from observed BizHawk state and raw LDH writes.

Expected bytes come only from native traces, never the translated sequencer.
The instruction-runner comparison is retained as corroboration, not as the
source of expected output. Incomplete/cross-frame pairs and uncaptured writes
are explicitly reported instead of being silently treated as matched.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
import csv
import hashlib
import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]
PROFILES = {
    "thps1": ("a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c", 0xDEE0),
    "thps2": ("9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3", 0xCEE0),
}


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def read_rows(path: Path) -> list[dict]:
    with path.open(newline="") as stream:
        return list(csv.DictReader(stream, delimiter="\t"))


def capture(directory: Path) -> dict:
    run = json.loads((directory / "run.json").read_text())
    assert run["probeCompleted"] and run["originalsUnchanged"] and run["exitCode"] == 0
    profile = run["intervention"]["profile"]
    expected_hash, state_base = PROFILES[profile]
    rom = Path(run["copiedRom"]).read_bytes()
    assert sha(rom) == expected_hash
    pairs = defaultdict(dict)
    for row in read_rows(directory / "drains.tsv"):
        pair = pairs[int(row["drain"])]
        assert row["kind"] in ("before", "after") and row["kind"] not in pair
        pair[row["kind"]] = row
    writes = defaultdict(list)
    raw_writes = read_rows(directory / "register-writes.tsv")
    for row in raw_writes:
        bank, pc = int(row["actual_bank"]), int(row["PC"], 16)
        instruction = bytes.fromhex(row["instruction_hex"])
        offset = bank * 16384 + pc - 0x4000
        assert instruction[0] in (0xE0, 0xE2)
        assert rom[offset:offset + len(instruction)] == instruction
        assert rom[bank * 16384 + 0x2000:bank * 16384 + 0x2010].hex() == row["bank_fingerprint"]
        register = int(row["register"], 16)
        assert 0xFF10 <= register <= 0xFF26 or 0xFF30 <= register <= 0xFF3F
        if instruction[0] == 0xE0:
            assert register == 0xFF00 + instruction[1]
        writes[int(row["drain"])].append(row)
    corroboration = json.loads((directory / "source-instruction-comparison.json").read_text())
    corroborated = {r["drain"] for r in corroboration["results"] if r["status"] == "match"}
    cases, exclusions = [], []
    for number, pair in sorted(pairs.items()):
        if set(pair) != {"before", "after"}:
            exclusions.append(dict(drain=number, reason="incomplete-at-capture-bound"))
            continue
        before, after = pair["before"], pair["after"]
        if (before["frame"], before["actual_bank"]) != (after["frame"], after["actual_bank"]):
            exclusions.append(dict(drain=number, reason="frame-or-bank-transition"))
            continue
        assert number in corroborated
        before_state = bytes.fromhex(before["state_hex"])
        after_state = bytes.fromhex(after["state_hex"])
        assert len(before_state) == len(after_state) == 288
        selected = writes[number]
        first, last = int(before["first_write"]), int(after["last_write"])
        assert [int(r["ordinal"]) for r in selected] == list(range(first, last + 1))
        assert all(r["actual_bank"] == before["actual_bank"] for r in selected)
        cases.append(dict(drain=number, frame=int(before["frame"]), bank=int(before["actual_bank"]),
                          selectedBank=int(before["bank_shadow"]),
                          beforeHex=before_state.hex(), afterHex=after_state.hex(),
                          writes=[[int(r["register"], 16), int(r["A_before_LDH"], 16)] for r in selected]))
    included_ids = {r["drain"] for r in cases}
    restorations = [dict(drain=int(r["drain"]), frame=int(r["frame"]), channel=int(r["channel"]),
                         musicFlags=int(r["music_flags"], 16), includedInCases=int(r["drain"]) in included_ids)
                    for r in read_rows(directory / "restorations.tsv")]
    outside = sum(len(group) for number, group in writes.items() if number not in included_ids)
    result = dict(profile=profile, romSha256=expected_hash, stateBase=state_base,
                  sourceDirectory=directory.resolve().relative_to(ROOT).as_posix(),
                  intervention=run["intervention"],
                  effectRequestPolicy="Pending selector injection bypasses native priority/repeat gating",
                  traceSha256={name: sha((directory / name).read_bytes()) for name in
                               ("drains.tsv", "register-writes.tsv", "restorations.tsv", "run.json")},
                  cases=cases, excludedPairs=exclusions, registerWritesOutsideCases=outside,
                  restorationObservations=restorations)
    print(f"{profile}: {len(cases)} native state pairs, {sum(len(c['writes']) for c in cases)} writes; "
          f"{outside} writes outside included pairs, restoration included={any(r['includedInCases'] for r in restorations)}")
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, default=ROOT
                        / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps12AudioDrains.json")
    args = parser.parse_args()
    result = dict(schemaVersion=1,
                  scope="Exact native before/after 288-byte driver state and ordered raw register writes; no cycle timing or PCM assertion",
                  captures=[capture(directory) for directory in args.capture])
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n")


if __name__ == "__main__":
    main()

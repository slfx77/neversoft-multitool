"""Census source-referenced THPS1/2 music banks and four-channel descriptors.

This inventories tables and literal native descriptor semantics. It does not
execute the games or claim a complete sequence interpreter or PCM renderer.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "tools/reverse-engineering/gbc"))
import gbc_disasm
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

PROFILES = [
    dict(id="thps1", title="Tony Hawk's Pro Skater",
         sha256="a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c",
         banks=[1, 8], music=0x4D2A, effects=0x4D48, select=0x129F,
         bank_table=0x12B5, bank_table_end=0x12C7, state=0xDEE0,
         selected_bank=0xC4F6, driver_delta=0),
    dict(id="thps2", title="Tony Hawk's Pro Skater 2",
         sha256="9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3",
         banks=[1, 2], music=0x4D2F, effects=0x4D4D, select=0x129A,
         bank_table=0x12B3, bank_table_end=0x12C2, state=0xCEE0,
         selected_bank=0xC644, driver_delta=5),
]


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def offset(bank: int, address: int) -> int:
    if not 0x4000 <= address < 0x8000:
        raise ValueError("Expected switchable ROM address")
    return bank * 0x4000 + address - 0x4000


def descriptor(rom: bytes, bank: int, address: int) -> dict:
    at = offset(bank, address)
    if address + 9 > 0x8000:
        raise ValueError("Descriptor crosses bank")
    raw = rom[at:at + 9]
    channels = []
    for index, pointer in enumerate(struct.unpack_from("<4H", raw, 1)):
        # Native 4454 compares only the high byte with FF; preserve that test.
        if pointer >> 8 == 0xFF:
            status, physical = "keep-existing-channel", None
        elif pointer == 0:
            status, physical = "stop-channel", None
        else:
            status, physical = "start-channel-sequence", offset(bank, pointer)
        channels.append(dict(channel=index, pointer=pointer, sourceOffset=physical, status=status))
    return dict(bank=bank, address=address, sourceOffset=at, bytes=9,
                sourceHex=raw.hex(), sha256=sha(raw), rateByte=raw[0], channels=channels)


def excerpt(rom: bytes, first: int, end: int) -> str:
    lines = []
    while first < end:
        ins = gbc_disasm.decode(rom, first)
        if first + ins.size > end:
            raise ValueError("Excerpt endpoint is not an instruction boundary")
        lines.append(ins.text())
        first += ins.size
    return "\n".join(lines) + "\n"


def inspect(profile: dict, out: Path) -> dict:
    path = gbc_rom(profile["title"])
    rom = path.read_bytes()
    assert sha(rom) == profile["sha256"]
    delta = profile["driver_delta"]
    for bank in profile["banks"]:
        assert rom[offset(bank, 0x43F4 + delta):offset(bank, 0x43F4 + delta) + 3] == b"\x21" + struct.pack("<H", profile["music"])
        assert rom[offset(bank, 0x4414 + delta):offset(bank, 0x4414 + delta) + 3] == b"\x21" + struct.pack("<H", profile["effects"])
    song_count = (profile["effects"] - profile["music"]) // 2
    assert song_count == 15
    selected_banks = rom[profile["bank_table"]:profile["bank_table"] + song_count]
    assert set(selected_banks) == set(profile["banks"])
    bank_rows = []
    for bank in profile["banks"]:
        music_table = rom[offset(bank, profile["music"]):offset(bank, profile["effects"])]
        music = [dict(index=index, **descriptor(rom, bank, pointer))
                 for index, pointer in enumerate(struct.unpack("<15H", music_table))]
        # The source-referenced effect pointer table ends exactly at its earliest
        # subsequent descriptor. The stop descriptor lies before both tables.
        cursor, first_descriptor = profile["effects"], 0x8000
        effects = []
        while cursor < first_descriptor:
            assert len(effects) < 128
            pointer = struct.unpack_from("<H", rom, offset(bank, cursor))[0]
            assert 0x4000 <= pointer <= 0x8000 - 9
            if pointer > profile["effects"]:
                first_descriptor = min(first_descriptor, pointer)
            effects.append(dict(index=len(effects), **descriptor(rom, bank, pointer)))
            cursor += 2
        assert cursor == first_descriptor
        assert len(effects) == (29 if profile["id"] == "thps1" else 32)
        bank_rows.append(dict(bank=bank, musicTableAddress=profile["music"],
                              musicTableHex=music_table.hex(), music=music,
                              effectTableAddress=profile["effects"],
                              effectTableEnd=cursor, effects=effects))
    logical = []
    for index, bank in enumerate(selected_banks):
        row = next(row for row in bank_rows if row["bank"] == bank)["music"][index]
        logical.append(dict(index=index, selectedBank=bank, descriptorAddress=row["address"],
                            sourceOffset=row["sourceOffset"], sourceHex=row["sourceHex"],
                            rateByte=row["rateByte"], channels=row["channels"]))
    assert all(any(c["status"] == "start-channel-sequence" for c in row["channels"]) for row in logical[1:])
    assert all(c["status"] == "stop-channel" for c in logical[0]["channels"])
    prefix_len = profile["music"] - 0x4000 - 9
    shared_prefix = rom[0x4000:0x4000 + prefix_len]
    matching_banks = [bank for bank in range(1, len(rom) // 0x4000)
                      if rom[bank * 0x4000:bank * 0x4000 + prefix_len] == shared_prefix]
    assert matching_banks == profile["banks"]
    first_music = min(row["descriptorAddress"] for row in logical[1:])
    effect_range = (profile["effects"], first_music)
    shared_effects = rom[offset(profile["banks"][0], effect_range[0]):offset(profile["banks"][0], effect_range[1])]
    assert all(rom[offset(bank, effect_range[0]):offset(bank, effect_range[1])] == shared_effects for bank in profile["banks"])
    for label, first, end in [
        ("bank-selector", profile["select"], profile["bank_table"]),
        ("effect-request", 0x3F9A, 0x3FD4),
        ("descriptor-loader", 0x43E7 + delta, 0x44A0 + delta),
        ("rate-accumulator", 0x4216 + delta, 0x4226 + delta),
    ]:
        (out / f"{profile['id']}-{label}.txt").write_text(excerpt(rom, first, end))
    return dict(profile=profile, sourcePath=str(path), sharedDriverAndLookupPrefixBytes=prefix_len,
                matchingDriverBanks=matching_banks, sharedEffectsRange=effect_range,
                sharedEffectsSha256=sha(shared_effects),
                sharedEffectsBytes=len(shared_effects), musicBankBytes=selected_banks.hex(),
                trailingBytesBeforeNextHelper=rom[profile["bank_table"] + song_count:profile["bank_table_end"]].hex(),
                trailingStatus="Uninterpreted; physical music table contains 15 entries and has no runtime range guard",
                effectPriorityAddress=0x3FD4,
                effectPriorityHex=rom[0x3FD4:0x3FD4 + len(bank_rows[0]["effects"])].hex(),
                banks=bank_rows, logicalMusic=logical, nonemptyLogicalMusic=14,
                status="Source table census; sequence bytecode interpretation and authored timing remain unfinished")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12-audio-tables")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    result = dict(schemaVersion=1, titles=[inspect(profile, args.output) for profile in PROFILES])
    (args.output / "census.json").write_text(json.dumps(result, indent=2))
    print(json.dumps([dict(title=row["profile"]["id"], banks=row["matchingDriverBanks"],
                           music=row["nonemptyLogicalMusic"], effects=len(row["banks"][0]["effects"]) - 1,
                           sharedEffectsBytes=row["sharedEffectsBytes"]) for row in result["titles"]]))


if __name__ == "__main__":
    main()

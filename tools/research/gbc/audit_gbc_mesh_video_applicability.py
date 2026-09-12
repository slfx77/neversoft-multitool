"""Retain exact local evidence for the bounded GBC mesh/video applicability audit.

Reads the existing inventory, three original ZIP members and retained censuses.
Does not execute code, launch an emulator, scan signatures or claim ROM coverage.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import zipfile


ROOT = Path(__file__).resolve().parents[3]
OUTPUT = ROOT / "TestOutput/gbc-mesh-video-applicability"
INPUTS = (
    "TestOutput/gbc-inventory/inventory.json",
    "TestOutput/gbc-thps12-graphics/graphics.json",
    "TestOutput/gbc-thps1-sprites/sprites.json",
    "TestOutput/gbc-thps2-sprites/sprites.json",
    "TestOutput/gbc-thps3/census.json",
    "TestOutput/gbc-thps3-sprites/sprites.json",
    "TestOutput/gbc-thps3-sprite-clips/census.json",
)
SHAS = (
    "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c",
    "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3",
    "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec",
)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def source(rom, bank, address, size):
    assert size > 0 and 0 <= address < 0x8000
    assert address + size <= (0x4000 if bank == 0 else 0x8000)
    offset = address if bank == 0 else bank * 0x4000 + address - 0x4000
    raw = rom[offset:offset + size]
    assert len(raw) == size
    return dict(bank=bank, address=address, romOffset=offset, bytes=size,
                rawHex=raw.hex(), sha256=digest(raw))


def main():
    inputs = []
    documents = {}
    for name in INPUTS:
        raw = (ROOT / name).read_bytes()
        documents[name] = json.loads(raw)
        inputs.append(dict(path=name, bytes=len(raw), sha256=digest(raw)))
    inventory = documents[INPUTS[0]]
    roms = []
    protected = []
    for expected in SHAS:
        row = next(row for row in inventory["roms"] if row["sha256"] == expected)
        binding = next(item for item in row["sources"] if Path(item["archive"]).is_file())
        path = Path(binding["archive"])
        before = path.stat()
        archive_hash = digest(path.read_bytes())
        with zipfile.ZipFile(path) as archive:
            rom = archive.read(binding["member"])
        assert digest(rom) == expected and len(rom) == row["size"]
        after = path.stat()
        assert before.st_size == after.st_size and before.st_mtime_ns == after.st_mtime_ns
        assert digest(path.read_bytes()) == archive_hash
        protected.append(dict(title=f"THPS{len(roms) + 1}", romSha256=expected,
                              romBytes=len(rom), archiveSha256=archive_hash,
                              sourceUnchanged=True))
        roms.append(rom)
    legacy = documents[INPUTS[4]]
    clips = documents[INPUTS[6]]
    report = dict(
        schemaVersion=1,
        scope="Local source/retained-census audit; no whole-ROM code/data partition or mesh/video absence proof",
        nativeCalls=0, originalInstructionsExecuted=0, inputs=inputs, roms=protected,
        thps1UnboundStaticMap2=source(roms[0], 7, 0x4362, 8),
        thps1ScrollingOutsideFiveLevelCatalog=[
            dict(index=index, descriptor=source(roms[0], 7, 0x4522 + 8 * index, 8))
            for index in (6, 7, 8)],
        thps1ScrollingNull0=source(roms[0], 7, 0x4522, 8),
        thps2UnboundStaticMaps=[
            dict(index=index, descriptor=source(roms[1], 8, 0x68D5 + 8 * index, 8))
            for index in (1, 3, 4, 5, 6, 9, 14, 20)],
        thps2DisplayNativeCallbackHandlers=source(roms[1], 0, 0x1992, 4),
        thps3Bitmap6=source(roms[2], 0, 0x055A, 15),
        thps3HighColor2=source(roms[2], 0, 0x2130, 16),
        legacyFixedWalker=dict(instructions=legacy["fixed_direct_flow_instructions"],
                              unresolvedEdges=legacy["fixed_unresolved"],
                              interpretation="Historical walker stops; not a current unresolved-consumer count"),
        legacyBankedCalls=[dict(callAddress=pc, selectedBank=bank, target=target,
                               source=source(roms[2], 0, pc - 7, 10))
                          for pc, bank, target in (
                              (0x2569, 1, 0x4C94), (0x2573, 1, 0x4CC4),
                              (0x258B, 1, 0x4CDB), (0x25C0, 3, 0x4000),
                              (0x25EB, 1, 0x4D09), (0x2628, 2, 0x76FA),
                              (0x2632, 2, 0x7419), (0x2663, 1, 0x4000),
                              (0x2EC1, 2, 0x73D5), (0x21B0, 0x3D, 0x4009))],
        inlineDispatchAt25F1=source(roms[2], 0, 0x25EE, 18),
        playerControllerWalkerStops=clips["unresolvedControllerEdges"],
        bank5OwnedIntervals=clips["bank5OwnedIntervals"],
        bank5RemainingBytes=clips["bank5RemainingBytes"],
        conclusion="Examined visual families have raster/OAM consumers. Whole-cartridge mesh and encoded-video applicability remain open.",
    )
    OUTPUT.mkdir(parents=True, exist_ok=True)
    (OUTPUT / ".keep").touch()
    target = OUTPUT / "audit.json"
    encoded = (json.dumps(report, indent=2) + "\n").encode("utf-8")
    target.write_bytes(encoded)
    print(json.dumps(dict(output=str(target), bytes=len(encoded), sha256=digest(encoded),
                          originalSourcesUnchanged=True), indent=2))


if __name__ == "__main__":
    main()

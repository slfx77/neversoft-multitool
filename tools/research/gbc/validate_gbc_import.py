"""Import the supplied GBC archives and verify every published byte independently."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import zipfile

from inventory_gbc_sources import DEFAULT_NAMES, ROOT, header


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--generator", type=Path, required=True)
    ap.add_argument("--sources", type=Path, default=Path.home() / "Downloads")
    ap.add_argument("--research", type=Path, default=ROOT / "TestOutput/gbc-research-cache")
    ap.add_argument("--samples", type=Path, default=ROOT / "Sample/Builds")
    ap.add_argument("--output", type=Path, required=True)
    args = ap.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    inputs = [(args.sources / name).resolve(strict=True) for name in DEFAULT_NAMES]
    expected = {}
    originals = {}
    for path in inputs:
        raw = path.read_bytes()
        archive_hash = digest(raw)
        originals[str(path)] = archive_hash
        with zipfile.ZipFile(path) as archive:
            assert archive.testzip() is None
            members = [member for member in archive.infolist() if member.filename.lower().endswith(".gbc")]
            assert len(members) == 1
            member = members[0]
            rom = archive.read(member)
        record = expected.setdefault(digest(rom), dict(rom=rom, header=header(rom), packages={}))
        package = record["packages"].setdefault(archive_hash, dict(raw=raw, member=member.filename, crc=member.CRC, sources=[]))
        package["sources"].append(str(path))
    assert len(expected) == 3 and sum(len(v["packages"]) for v in expected.values()) == 3
    command = ["dotnet", str(args.generator.resolve(strict=True)), "--research-root", str(args.research.resolve()),
               "--sample-root", str(args.samples.resolve())]
    for path in inputs:
        command.extend(["--gbc-archive", str(path)])
    result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True)
    (args.output / "import.log").write_text(result.stdout + result.stderr, encoding="utf-8")
    assert result.returncode == 0, result.stdout + result.stderr
    published = []
    for root in (args.research, args.samples):
        catalog = json.loads((root / "gbc-catalog.json").read_text(encoding="utf-8"))
        assert (catalog["sourceFiles"], catalog["uniquePackages"], catalog["duplicatePackages"], catalog["uniqueRoms"]) == (5, 3, 2, 3)
        assert {v["romSha256"] for v in catalog["variants"]} == set(expected)
        for variant in catalog["variants"]:
            record = expected[variant["romSha256"]]
            rom_path = root / variant["romPath"]
            assert rom_path.read_bytes() == record["rom"]
            assert variant["romBytes"] == len(record["rom"])
            assert variant["header"]["headerHex"].lower() == record["header"]["source_hex"]
            variant_root = root / variant["outputPath"]
            assert json.loads((variant_root / "variant.json").read_text()) == variant
            index = json.loads((variant_root.parent.parent / "gbc-index.json").read_text())
            assert variant in index["variants"]
            assert {p["sha256"] for p in variant["packages"]} == set(record["packages"])
            for package in variant["packages"]:
                original = record["packages"][package["sha256"]]
                assert package["memberName"] == original["member"] and package["memberCrc32"] == original["crc"]
                assert sorted(package["sources"]) == sorted(original["sources"])
                assert package["bytes"] == len(original["raw"])
                assert (variant_root / "Sources" / package["sha256"] / "original.zip").read_bytes() == original["raw"]
            published.append(dict(path=str(rom_path.resolve()), sha256=variant["romSha256"], bytes=variant["romBytes"]))
    assert all(digest(Path(path).read_bytes()) == value for path, value in originals.items())
    report = dict(schemaVersion=1, passed=True, originalArchives=originals, sourceArchivesUnchanged=True,
                  sourceReferences=5, uniquePackages=3, distinctCartridges=3, publishedCartridges=published, command=command)
    (args.output / "validation.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(dict(passed=True, sourceReferences=5, uniquePackages=3, distinctCartridges=3,
                          verifiedRomCopies=len(published), originalsUnchanged=True)))


if __name__ == "__main__":
    main()

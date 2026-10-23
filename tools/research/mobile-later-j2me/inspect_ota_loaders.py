"""Static javap evidence for every supplied InfoSpace Nokia OTA loader.

Reads original JARs and disassembles their corresponding preserved classes.
Does not load or execute Java game code. Run from the repository root.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import zipfile

from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def inspect(output):
    root = Path("Sample/Builds")
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    output.mkdir(parents=True, exist_ok=True)
    report = []
    for variant in catalog["variants"]:
        if variant["status"] != "imported" or variant["title"]["id"] not in ("thp8-j2me", "thpg-j2me"):
            continue
        directory = root / variant["outputPath"]
        package = package_in(directory)
        assert hashlib.sha256(package.read_bytes()).hexdigest() == variant["sha256"]
        with zipfile.ZipFile(package) as archive:
            tones = []
            for name in archive.namelist():
                if not re.fullmatch(r"res(?:[0-9]+)?\.raw", name):
                    continue
                data = archive.read(name)
                for entry in read_bundle(data):
                    if entry["type"] == 2:
                        body = data[entry["offset"]:entry["offset"] + entry["length"]]
                        tones.append(dict(bundle=name, resourceId=entry["id"], offset=entry["offset"],
                                          bytes=len(body), sha256=hashlib.sha256(body).hexdigest()))
            if not tones:
                continue
            classes = []
            for name in archive.namelist():
                if not name.endswith(".class"):
                    continue
                data = archive.read(name)
                if b"com/nokia/mid/sound/Sound" not in data:
                    continue
                path = directory / "Contents" / name
                assert path.read_bytes() == data
                dump = subprocess.run(["javap", "-c", "-p", str(path)], capture_output=True,
                                      text=True, check=True).stdout
                lines = dump.splitlines()
                constructors = [i for i, line in enumerate(lines)
                                if 'com/nokia/mid/sound/Sound."<init>":([BI)V' in line]
                assert len(constructors) == 2
                assert "iconst_1" in lines[constructors[0] - 1]
                assert "iconst_5" in lines[constructors[1] - 1]
                # Preserve the complete method disassembly so the type-minus-two
                # selection and zero-index branch can be checked, not inferred
                # merely from a constant-pool reference to Sound.
                target = output / (variant["sha256"][:12] + "-" + path.stem + ".txt")
                target.write_text(dump, encoding="utf-8")
                excerpts = ["\n".join(lines[max(0, index - 75):index + 2]) for index in constructors]
                classes.append(dict(path=name, sha256=hashlib.sha256(data).hexdigest(),
                                    disassembly=str(target), constructorContexts=excerpts))
            assert len(classes) == 1
            report.append(dict(package=variant["sha256"], title=variant["title"]["id"],
                               tones=tones, classes=classes))
    assert len(report) == 12 and sum(len(item["tones"]) for item in report) == 69
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("output/mobile-infospace-ota-loaders"))
    args = parser.parse_args()
    report = inspect(args.output)
    (args.output / "audit.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(packages=len(report), tones=sum(len(item["tones"]) for item in report))))

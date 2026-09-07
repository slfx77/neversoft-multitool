"""Audit all imported THAW animation callers via static javap, never game execution.

Main-class variants must have identical disassembly after constant-pool index
normalization and the two verified Motorola repaint/serviceRepaints owner
substitutions. Every source class SHA and package mapping remains in the report.
"""
import argparse
import hashlib
import json
import re
import subprocess
from pathlib import Path


def audit(builds, javap, output):
    catalog = json.loads((builds / "mobile-catalog.json").read_text(encoding="utf-8"))
    callers, packages = {}, []
    for variant in catalog["variants"]:
        if variant["status"] != "imported" or variant["title"]["id"] != "thaw-j2me":
            continue
        directory = builds / variant["outputPath"] / "Contents"
        hashes = {name: hashlib.sha256((directory / name).read_bytes()).hexdigest()
                  for name in ("i.class", "h.class", "a.class", "k.class", "THAW.class")}
        packages.append(dict(directory=str(directory), hashes=hashes))
        if hashes["THAW.class"] not in callers:
            result = subprocess.run([str(javap), "-c", "-p", "-s", "-classpath", str(directory), "THAW"],
                                    text=True, capture_output=True, check=True, timeout=60).stdout
            output.mkdir(parents=True, exist_ok=True)
            (output / (hashes["THAW.class"] + ".txt")).write_text(result, encoding="utf-8", newline="\n")
            normalized = re.sub(r"#\d+", "#CP", result)
            for method in ("repaint", "serviceRepaints"):
                normalized = normalized.replace("com/hellomoto/fullscreen/FullCn." + method + ":()V",
                                                "javax/microedition/lcdui/Canvas." + method + ":()V")
            callers[hashes["THAW.class"]] = dict(loaderSha256=hashes["i.class"], normalized=normalized)
    profiles = {}
    for main, caller in callers.items():
        loader = caller["loaderSha256"]
        if loader in profiles:
            assert caller["normalized"] == profiles[loader], "Unexpected main-class instruction divergence"
        else:
            profiles[loader] = caller["normalized"]
    assert len(packages) == 11 and len(profiles) == 2 and len(callers) == 4
    result = dict(packages=packages, profiles=len(profiles), mainClassRevisions=len(callers),
                  comparison="All main-class instructions match per profile after CP-number normalization and only the two audited Motorola repaint owner substitutions.")
    (output / "audit.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8", newline="\n")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("builds", type=Path)
    parser.add_argument("javap", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    report = audit(args.builds, args.javap, args.output)
    print(json.dumps(dict(packages=len(report["packages"]), profiles=report["profiles"], mainClassRevisions=report["mainClassRevisions"])))

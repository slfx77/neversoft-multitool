"""Run a released THPS1 bitmap CLI once in a fresh directory, then verify exact outputs.

No build or emulator is launched. Original ROM, CLI, fixtures and verifier
sources are pinned before/after. Prior exports and binaries are never replaced.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time

from thps1_sprites import ROM_PATH, ROOT


def identity(path):
    raw = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(raw),
                sha256=hashlib.sha256(raw).hexdigest(), mtimeNs=path.stat().st_mtime_ns)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", type=Path, required=True)
    parser.add_argument("--expected-cli-sha256", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    assert not args.output.exists(), "Use a fresh output directory; preserve previous runs"
    args.output.mkdir(parents=True)
    (args.output / ".keep").write_text("Actual THPS1 bitmap CLI and independent complete-file verification.\n", encoding="utf-8")
    source_dir = args.output / "source"
    source_dir.mkdir()
    copied_rom = source_dir / "game.gbc"
    shutil.copy2(ROM_PATH, copied_rom)
    research = Path(__file__).resolve().parent
    golden = ROOT / "tests/NeversoftMultitool.Tests/GoldenFiles"
    protected = [ROM_PATH, copied_rom, args.cli, args.cli.with_suffix(".deps.json"),
                 args.cli.with_suffix(".runtimeconfig.json"), args.cli.parent / "SixLabors.ImageSharp.dll",
                 golden / "GbcThps1Screens.json", golden / "GbcThps1ExtraScrolling.json",
                 research / "validate_thps1_bitmaps.py", research / "validate_thps1_extra_scrolling.py",
                 research / "thps12_graphics.py", Path(__file__)]
    before = [identity(path) for path in protected]
    assert before[2]["sha256"] == args.expected_cli_sha256.lower(), "Released CLI identity differs"
    assert before[0]["sha256"] == before[1]["sha256"]
    export = args.output / "export"
    commands = [
        ["dotnet", str(args.cli.resolve()), "gbc-bitmaps", str(copied_rom.resolve()), "-o", str(export.resolve())],
        [sys.executable, "-B", str(research / "validate_thps1_bitmaps.py"), str(copied_rom.resolve()),
         "--export", str(export.resolve()), "--golden", str(golden / "GbcThps1Screens.json"),
         "--extra-golden", str(golden / "GbcThps1ExtraScrolling.json"), "--require-extra",
         "--output", str((args.output / "verification.json").resolve())]
    ]
    report = dict(status="running", protectedBefore=before, commands=commands, runs=[])
    started = time.monotonic()
    report_path = args.output / "run.json"
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    try:
        for index, command in enumerate(commands):
            start = time.monotonic()
            result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True,
                                    encoding="utf-8", errors="replace", timeout=180)
            log = args.output / ("cli.log" if index == 0 else "verifier.log")
            log.write_text(result.stdout + result.stderr, encoding="utf-8")
            report["runs"].append(dict(exitCode=result.returncode, seconds=round(time.monotonic() - start, 3),
                                       log=log.name, logSha256=identity(log)["sha256"]))
            assert result.returncode == 0, (command, result.stdout, result.stderr)
        verification = json.loads((args.output / "verification.json").read_bytes())
        assert verification["passed"] and verification["backgrounds"] == 55
        assert verification["extraScrolling"]["backgrounds"] == 3
        report["status"] = "passed"
        report["verificationSha256"] = identity(args.output / "verification.json")["sha256"]
        report["completeFiles"] = verification["completeFiles"]
        report["backgrounds"] = verification["backgrounds"]
        report["staticPixels"] = verification["pixels"]
        report["extraPixels"] = verification["extraScrolling"]["pixels"]
    finally:
        report["protectedAfter"] = [identity(path) for path in protected]
        report["originalsUnchanged"] = report["protectedAfter"] == before
        report["seconds"] = round(time.monotonic() - started, 3)
        if report["status"] != "passed":
            report["status"] = "failed"
        report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        assert report["originalsUnchanged"], "A protected source, binary, fixture or verifier changed"
    print(json.dumps({key: report[key] for key in ("status", "seconds", "backgrounds", "completeFiles",
                                                  "staticPixels", "extraPixels", "originalsUnchanged")}))


if __name__ == "__main__":
    main()

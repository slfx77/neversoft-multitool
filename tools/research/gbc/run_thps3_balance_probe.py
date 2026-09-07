"""Private controlled activation of the original THPS3 balance-display task.

Reproduces the six writes made by fixed14B0 for the existing D790 task and
bank2:77A3 entry. Native routine owns all positioning, palettes and OAM.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from run_bizhawk_probe import sha
from thps3_static_census import SHA


def audit(output, manifest):
    assert sha(output / "probe.lua") == manifest["generatedProbeSha256"]
    log = (output / "probe.txt").read_text()
    found = re.findall(r'balance-task frame=(\d+) root=([0-9A-F]{4}) before=([0-9A-F]{176}) after=([0-9A-F]{176})', log)
    assert len(found) == 1
    frame, root, before, after = found[0]
    root = int(root, 16)
    assert int(frame) == 2700
    expected = bytearray.fromhex(before)
    writes = [(1, 1), (2, 2), (3, (root + 0x50) & 255),
              (4, (root + 0x50) >> 8), (0x57, 0x77), (0x56, 0xA3)]
    records = []
    for relative, value in writes:
        records.append(dict(address=root + relative, before=expected[relative], after=value))
        expected[relative] = value
    assert expected == bytes.fromhex(after)
    assert bytes.fromhex(before)[0x56:0x58] == b"\x10\x15"
    return dict(applications=1, frame=2700, taskRoot=root, beforeHex=before,
                afterHex=after, inputWrites=records,
                scope="Original14B0 task activation writes for native2:77A3; controlled scheduling input, no natural balance-state claim")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    rom, output = args.rom.resolve(strict=True), args.output.resolve()
    if sha(rom) != SHA: parser.error("Requires verified THPS3 cartridge")
    command = [sys.executable, "-B", str(Path(__file__).with_name("run_bizhawk_probe.py")), str(rom),
               "--output", str(output), "--frames", "2760", "--capture-every", "10", "--prepare-only"]
    for press in ("1200:Start:8", "1500:A:8", "1800:A:8", "2100:A:8", "2400:A:8"):
        command.extend(("--press", press))
    subprocess.run(command, check=True)
    probe = output / "probe.lua"
    source = probe.read_text()
    point = "    joypad.set(buttons)\n"
    assert source.count(point) == 1
    injection = '''    if frame==2700 then
      local function read(at) return memory.read_u8(at,"System Bus") end
      assert(read(0xFF70)%8==1,"source task probe requires WRAM bank1")
      local root=read(0xD790)+read(0xD791)*256
      assert(root>=0xC800 and root+0x58<0xD000,"task root outside fixed task region")
      local function snapshot()
        local parts={}
        for n=0,87 do parts[#parts+1]=string.format("%02X",read(root+n)) end
        return table.concat(parts)
      end
      assert(read(root+2)==0 and read(root+0x56)==0x10 and read(root+0x57)==0x15,"balance task is not at source150A idle-loop continuation1510")
      local before=snapshot()
      local writes={{1,1},{2,2},{3,(root+0x50)%256},{4,math.floor((root+0x50)/256)},{0x57,0x77},{0x56,0xA3}}
      for _,w in ipairs(writes) do memory.write_u8(root+w[1],w[2],"System Bus") end
      write_log(string.format("balance-task frame=%d root=%04X before=%s after=%s",frame,root,before,snapshot()))
    end
'''
    probe.write_text(source.replace(point, injection + point), encoding="ascii")
    path = output / "run.json"
    manifest = json.loads(path.read_text())
    manifest["probeGenerator"] = dict(path=str(Path(__file__).resolve()), sha256=sha(Path(__file__)))
    manifest["generatedProbeSha256"] = sha(probe)
    manifest["intervention"] = dict(kind="nativeBalanceTaskActivation", sourceRoutine=0x14B0,
                                    taskPointer=0xD790, bank=2, entry=0x77A3, firstFrame=2700,
                                    inputWriteCount=6)
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    started = time.monotonic()
    with (output / "stdout.txt").open("wb") as stdout, (output / "stderr.txt").open("wb") as stderr:
        process = subprocess.Popen(manifest["command"], cwd=output / "runtime",
                                   env=dict(os.environ, NM_GBC_PROBE_CONFIG=str(output / "probe-config.lua")),
                                   startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW,
                                   stdout=stdout, stderr=stderr)
        manifest.update(status="running", pid=process.pid)
        path.write_text(json.dumps(manifest, indent=2) + "\n")
        try:
            code = process.wait(timeout=180)
            manifest.update(status="exited", exitCode=code)
        except subprocess.TimeoutExpired:
            process.kill(); process.wait()
            manifest.update(status="timeout", exitCode=process.returncode)
    log = (output / "probe.txt").read_text() if (output / "probe.txt").exists() else ""
    manifest.update(elapsedSeconds=round(time.monotonic() - started, 3),
                    probeCompleted="complete frame=2760" in log,
                    originalsUnchanged=all(sha(Path(p)) == value for p, value in manifest["originalHashes"].items()))
    if manifest["probeCompleted"]: manifest["interventionAudit"] = audit(output, manifest)
    path.write_text(json.dumps(manifest, indent=2) + "\n")
    print(json.dumps({k: manifest.get(k) for k in ("status", "probeCompleted", "originalsUnchanged", "interventionAudit")}))
    if manifest["status"] != "exited" or manifest["exitCode"] != 0 or not manifest["probeCompleted"] or not manifest["originalsUnchanged"]:
        raise SystemExit(1)


if __name__ == "__main__": main()

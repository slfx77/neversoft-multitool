"""Private paired native THPS1 object-program calls and one source loop input."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from run_bizhawk_probe import sha
from thps1_sprites import SHA256


LUA = '''
local timeline=assert(io.open(out.."timeline.tsv","w"))
local commands=assert(io.open(out.."timeline-commands.tsv","w"))
local inputs=assert(io.open(out.."timeline-inputs.tsv","w"))
timeline:write("operation\\tphase\\tframe\\tobject\\tPC\\tSP\\tA\\tB\\tC\\tD\\tE\\tF\\tH\\tL\\trom_bank\\twram_bank\\n")
commands:write("operation\\tframe\\taddress\\topcode\\n")
inputs:write("frame\\tkind\\tbefore_object\\tafter_object\\n")
local sequence,pending,controlled,last_native,finished=0,nil,false,nil,false
local private_ids={}
local function peek(at) return memory.read_u8(at,"System Bus") end
local function hex(at,count)
  local result={}
  for n=0,count-1 do result[#result+1]=string.format("%02X",peek(at+n)) end
  return table.concat(result)
end
local function save_phase(phase,address)
  local stem=out..string.format("timeline_%06d_%s",sequence,phase)
  dump(stem.."_bus.bin",0xC000,8192,"System Bus")
  dump(stem.."_io.bin",0xFF00,256,"System Bus")
  timeline:write(string.format("%d\\t%s\\t%d\\t%04X\\t%s\\t%02X\\t%02X\\n",sequence,phase,emu.framecount(),address,registers(),peek(0xC021),peek(0xFF70)%8))
  timeline:flush()
end
private_ids[1]=event.onmemoryexecute(function()
  local frame=emu.framecount()
  if frame<3300 or frame>=3540 or finished then return end
  local address=emu.getregister("D")*256+emu.getregister("E")
  if address~=0xC9A4 then return end
  assert(emu.getregister("H")*256+emu.getregister("L")==address+0x0E)
  local before=hex(address,35)
  local kind="restorePreviousNativeVm"
  if not controlled then
    memory.write_u8(address+0x0E,1,"System Bus")
    memory.write_u8(address+0x0F,4,"System Bus")
    memory.write_u8(address+0x11,0,"System Bus")
    controlled=true;kind="selectSourceProgram4"
  elseif last_native then
    for index=1,9 do memory.write_u8(address+0x0D+index,last_native[index],"System Bus") end
  end
  local after=hex(address,35)
  if before~=after or kind=="selectSourceProgram4" then
    inputs:write(string.format("%d\\t%s\\t%s\\t%s\\n",frame,kind,before,after));inputs:flush()
  end
end,0x2BD2,"nm-thps1-native-program-input","System Bus")
private_ids[2]=event.onmemoryexecute(function()
  local frame=emu.framecount()
  if frame<2700 or frame>=3600 then return end
  assert(pending==nil,"nested THPS1 program call")
  sequence=sequence+1;assert(sequence<=4096,"THPS1 paired-call bound")
  pending=emu.getregister("D")*256+emu.getregister("E")
  assert(pending>=0xC800 and pending<0xCC00)
  save_phase("before",pending)
end,0x2C7C,"nm-thps1-program-before","System Bus")
private_ids[3]=event.onmemoryexecute(function()
  if pending==nil then return end
  save_phase("after",pending)
  if controlled and pending==0xC9A4 and not finished then
    last_native={}
    for index=1,9 do last_native[index]=peek(pending+0x0D+index) end
    if last_native[1]==0 then finished=true;write_log("timeline-controlled-finished frame="..emu.framecount()) end
  end
  pending=nil
end,0x2BD7,"nm-thps1-program-after","System Bus")
private_ids[4]=event.onmemoryexecute(function()
  if pending==nil then return end
  local address=emu.getregister("H")*256+emu.getregister("L")
  commands:write(string.format("%d\\t%d\\t%04X\\t%02X\\n",sequence,emu.framecount(),address,peek(address)));commands:flush()
end,0x2CA2,"nm-thps1-program-command","System Bus")
for _,id in ipairs(private_ids) do assert(id and id~="" and id~="00000000-0000-0000-0000-000000000000") end
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    rom, output = args.rom.resolve(strict=True), args.output.resolve()
    if sha(rom) != SHA256: parser.error("Requires verified THPS1 ROM")
    command = [sys.executable, "-B", str(Path(__file__).with_name("run_bizhawk_probe.py")), str(rom),
               "--output", str(output), "--frames", "3600", "--capture-every", "300", "--prepare-only"]
    for press in ("600:Start:2", "1200:Right:2", "1500:A:2", "1800:A:2", "2100:A:2", "2400:A:2"):
        command.extend(("--press", press))
    subprocess.run(command, check=True)
    probe = output / "probe.lua"
    source = probe.read_text()
    assert source.count("local function main()") == 1
    source = source.replace("local function main()", LUA + "\nlocal function main()")
    source = source.replace("trace:close(); frames:close(); log:close()",
        'assert(pending==nil,"unpaired THPS1 program call at exit")\nwrite_log("timeline-pairs="..sequence.." controlled="..tostring(finished))\nfor _,id in ipairs(private_ids) do assert(event.unregisterbyid(id)) end\ntimeline:close();commands:close();inputs:close()\ntrace:close(); frames:close(); log:close()')
    probe.write_text(source, encoding="ascii")
    path = output / "run.json"
    manifest = json.loads(path.read_text())
    manifest.update(probeGenerator=dict(path=str(Path(__file__).resolve()), sha256=sha(Path(__file__))),
                    generatedProbeSha256=sha(probe),
                    intervention=dict(kind="sourceProgram4WithNativeVmContinuity", object=0xC9A4,
                                      inputHook=0x2BD2, firstFrame=3300, lastFrameExclusive=3540,
                                      fields="Initial state/selector/wait; later only previous actual native VM bytes0E..16"))
    startup = subprocess.STARTUPINFO(); startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW; startup.wShowWindow = subprocess.SW_HIDE
    started = time.monotonic()
    with (output / "stdout.txt").open("wb") as stdout, (output / "stderr.txt").open("wb") as stderr:
        process = subprocess.Popen(manifest["command"], cwd=output / "runtime",
            env=dict(os.environ, NM_GBC_PROBE_CONFIG=str(output / "probe-config.lua")), startupinfo=startup,
            creationflags=subprocess.CREATE_NO_WINDOW, stdout=stdout, stderr=stderr)
        manifest.update(status="running", pid=process.pid); path.write_text(json.dumps(manifest, indent=2) + "\n")
        try:
            manifest.update(status="exited", exitCode=process.wait(timeout=180))
        except subprocess.TimeoutExpired:
            process.kill(); process.wait(); manifest.update(status="timeout", exitCode=process.returncode)
    log = (output / "probe.txt").read_text() if (output / "probe.txt").exists() else ""
    manifest.update(elapsedSeconds=round(time.monotonic() - started, 3),
                    probeCompleted="complete frame=3600" in log and "timeline-pairs=" in log,
                    controlledFinished="timeline-controlled-finished" in log,
                    originalsUnchanged=all(sha(Path(p)) == value for p, value in manifest["originalHashes"].items()))
    path.write_text(json.dumps(manifest, indent=2) + "\n")
    print(json.dumps({key: manifest.get(key) for key in ("status", "probeCompleted", "controlledFinished", "originalsUnchanged")}))
    if manifest["exitCode"] != 0 or not manifest["probeCompleted"] or not manifest["controlledFinished"] or not manifest["originalsUnchanged"]:
        raise SystemExit(1)


if __name__ == "__main__": main()

"""Private bounded THPS2 terrain capture with one recorded source-stage selection."""
import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

from run_bizhawk_probe import sha
from thps2_art_service import ROOT, ROM, ROM_SHA256


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=ROM)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.resolve(strict=True)
    output = args.output.resolve()
    if sha(rom) != ROM_SHA256:
        parser.error('Requires the verified THPS2 cartridge')
    command = [sys.executable, '-B', str(Path(__file__).with_name('run_bizhawk_probe.py')), str(rom),
        '--output', str(output), '--frames', '3300', '--capture-every', '3300', '--prepare-only']
    for press in ('1200:Start:8', '1500:A:8', '1800:A:8', '2100:Down:8', '2200:A:8',
                  '2500:A:8', '2800:A:8', '3100:A:8'):
        command.extend(('--press', press))
    subprocess.run(command, check=True)
    source = Path(__file__).with_name('bizhawk_thps2_terrain_grid_probe.lua')
    shutil.copyfile(source, output/'probe.lua')
    path = output/'run.json'
    manifest = json.loads(path.read_text())
    protected = {p: dict(bytes=Path(p).stat().st_size, mtimeNs=Path(p).stat().st_mtime_ns, sha256=h)
                 for p, h in manifest['originalHashes'].items()}
    manifest.update(probeSource=dict(path=str(source.resolve()), sha256=sha(source)),
        intervention=dict(kind='sourceOwnedTHPS2StageSelectors', address=0x1C45, writes=[dict(address=a,value=v) for a,v in ((0xC5F2,0),(0xC5F5,0),(0xC5F6,1))], sourceTableOffset=0x18BBD, maximumApplications=1),
        scope='Original terrain lookup2E0D topreRET2E63 overframes3180..3300 afterone recorded globalstage1 selection at1C45; no clock inferred.',
        protectedOriginalIdentities=protected)
    (output/'.keep').write_text('Unfinished GBC terrain-grid native evidence.\n')
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    started = time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout, (output/'stderr.txt').open('wb') as stderr:
        process = subprocess.Popen(manifest['command'], cwd=output/'runtime',
            env=dict(os.environ, NM_GBC_PROBE_CONFIG=str(output/'probe-config.lua')),
            startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW, stdout=stdout, stderr=stderr)
        manifest.update(status='running', pid=process.pid)
        path.write_text(json.dumps(manifest, indent=2)+'\n')
        try:
            manifest.update(status='exited', exitCode=process.wait(timeout=180))
        except subprocess.TimeoutExpired:
            process.kill(); process.wait()
            manifest.update(status='timeout', exitCode=process.returncode)
    log = (output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    rows = []
    if (output/'terrain-grid.tsv').exists():
        with (output/'terrain-grid.tsv').open(newline='') as stream:
            rows = list(csv.DictReader(stream, delimiter='\t'))
    before = {r['index'] for r in rows if r['kind'] == 'before'}
    after = {r['index'] for r in rows if r['kind'] == 'after'}
    unchanged = all(Path(p).stat().st_size == v['bytes'] and Path(p).stat().st_mtime_ns == v['mtimeNs']
                    and sha(Path(p)) == v['sha256'] for p, v in protected.items())
    manifest.update(elapsedSeconds=round(time.monotonic()-started, 3), probeCompleted='complete frame=' in log,
        interventionAppliedExactlyOnce=log.count('selector-after 0,0,1 at1C45') == 1,
        originalsUnchanged=unchanged, pairedCalls=len(before & after), allCallsPaired=before == after)
    path.write_text(json.dumps(manifest, indent=2)+'\n')
    print(json.dumps({k: manifest[k] for k in ('status', 'probeCompleted', 'originalsUnchanged', 'pairedCalls', 'allCallsPaired')}))
    if manifest['status'] != 'exited' or manifest['exitCode'] != 0 or not manifest['probeCompleted'] or not unchanged or before != after or not before or not manifest['interventionAppliedExactlyOnce']:
        raise SystemExit(1)


if __name__ == '__main__':
    main()

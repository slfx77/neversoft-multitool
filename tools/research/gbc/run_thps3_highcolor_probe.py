"""Private bounded THPS3 scanline-palette oracle; original inputs stay read-only."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

from run_bizhawk_probe import ROOT, lua_string, sha
from thps3_static_census import SHA


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--selector', type=int, choices=(0, 1, 2), default=0)
    args = parser.parse_args()
    rom = args.rom.resolve(strict=True)
    if sha(rom) != SHA:
        parser.error('Requires the verified THPS3 cartridge')
    output = args.output.resolve()
    subprocess.run([sys.executable, '-B', str(Path(__file__).with_name('run_bizhawk_probe.py')),
        str(rom), '--output', str(output), '--frames', '960', '--capture-every', '120',
        '--prepare-only'], check=True)
    manifest_path = output / 'run.json'
    manifest = json.loads(manifest_path.read_text())
    source = Path(__file__).with_name('bizhawk_thps3_highcolor_probe.lua')
    shutil.copyfile(source, output / 'probe.lua')
    config = output / 'probe-config.lua'
    config.write_text('return {output=%s,selector=%d,last_frame=960,trace_frame=720}\n' %
                      (lua_string(str(output)), args.selector), encoding='ascii')
    manifest['probeSource'] = dict(path=str(source), sha256=sha(source))
    manifest['highColorSelector'] = args.selector
    manifest['intervention'] = None if args.selector == 0 else dict(
        kind='firstNativeHighColorSelectorOverride', address=0x1E90, register='C',
        before=0, after=args.selector, maximumApplications=1,
        purpose='Compare one source table record through the original loader/display; natural reachability is separate')
    manifest['captureBounds'] = dict(frames=960, tracedFrames=1, paletteChunks=160, writeStates=8)
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    started = time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout, (output/'stderr.txt').open('wb') as stderr:
        process = subprocess.Popen(manifest['command'], cwd=output/'runtime',
            env=dict(os.environ, NM_GBC_PROBE_CONFIG=str(config)), startupinfo=startup,
            creationflags=subprocess.CREATE_NO_WINDOW, stdout=stdout, stderr=stderr)
        manifest.update(status='running', pid=process.pid)
        manifest_path.write_text(json.dumps(manifest, indent=2)+'\n')
        try:
            code = process.wait(timeout=180)
            manifest.update(status='exited', exitCode=code)
        except subprocess.TimeoutExpired:
            process.kill(); process.wait()
            manifest.update(status='timeout', exitCode=process.returncode)
    manifest['elapsedSeconds'] = round(time.monotonic()-started, 3)
    manifest['originalsUnchanged'] = all(sha(Path(p)) == expected for p,expected in manifest['originalHashes'].items())
    log = (output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    manifest['probeCompleted'] = 'complete frame=960' in log
    manifest['interventionAppliedExactlyOnce'] = log.count('selector-override ') == (0 if args.selector == 0 else 1)
    manifest_path.write_text(json.dumps(manifest, indent=2)+'\n')
    print(json.dumps({k:manifest[k] for k in ('status','probeCompleted','elapsedSeconds','originalsUnchanged','interventionAppliedExactlyOnce')}))
    if manifest['status'] != 'exited' or not all(manifest[k] for k in ('probeCompleted','originalsUnchanged','interventionAppliedExactlyOnce')):
        raise SystemExit(1)


if __name__ == '__main__':
    main()

"""Run only our separately compiled numerical model on generated scratch inputs."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess

ROOT = Path('output/mobile-smaf-reference').resolve()


def sha(raw): return hashlib.sha256(raw).hexdigest()


def main():
    executable = ROOT / 'smaf-fm-reference.exe'
    rows=[]
    for name in json.loads((ROOT/'inputs.json').read_text()):
        source=Path(name).resolve(); assert source.parent == ROOT and source.suffix=='.sfm'
        pcm=source.with_suffix('.pcm'); report=source.with_suffix('.json')
        subprocess.run([str(executable),str(source),str(pcm),str(report)],check=True,timeout=180)
        raw=pcm.read_bytes(); stats=json.loads(report.read_text())
        assert len(raw)==stats['frames']*4 and stats['releaseFrames']<=48000*120
        rows.append(dict(name=source.stem,inputSha256=sha(source.read_bytes()),pcmSha256=sha(raw),**stats))
        print(json.dumps(rows[-1]),flush=True)
    def frames(name): return list(struct.iter_unpack('<hh',(ROOT/(name+'.pcm')).read_bytes()))
    left=frames('analytic-square-left');right=frames('analytic-square-right')
    assert len(left)==1640 and left[0]==(22,0) and left[90]==(2047,0) and left[191]==(2047,0)
    assert left[192]==(2046,0) and left[-2]==(1,0) and left[-1]==(0,0)
    assert all(a==d and b==c==0 for (a,b),(c,d) in zip(left,right,strict=True))
    assert all(pair==(0,0) for pair in frames('analytic-volume-zero'))
    base=(ROOT/'analytic-phase-base.pcm').read_bytes()
    continuous=(ROOT/'analytic-phase-continuous.pcm').read_bytes()
    restart=(ROOT/'analytic-phase-restart.pcm').read_bytes()
    assert base==continuous and base[:2400*4]==restart[:2400*4] and base[2400*4:]!=restart[2400*4:]
    tables=(ROOT/'tables.bin').read_bytes()
    assert len(tables)==68804 and sha(tables)=='7b45e7970e1a347a48819046e18f3dd070f515901f94724fd6cdaf5c237cf18e'
    output=dict(model='PortableSmafFm1',tableSha256=sha(tables),analyticAssertionsPassed=True,
                referenceSourceSha256=sha(Path('tools/research/mobile-jamdat/smaf_fm_reference.c').read_bytes()),
                referenceExecutableSha256=sha(executable.read_bytes()),renders=rows)
    (ROOT/'verified.json').write_text(json.dumps(output,indent=2)+'\n',encoding='utf-8',newline='\n')


if __name__ == '__main__': main()

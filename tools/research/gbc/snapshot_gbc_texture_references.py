"""Preserve the exact reference/golden chain used by completed Windows route runs."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

ROOT=Path(__file__).resolve().parents[3]
def sha(data):return hashlib.sha256(data).hexdigest()


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--output',type=Path,required=True)
    ap.add_argument('--run',type=Path,action='append',required=True)
    args=ap.parse_args();output=args.output.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and not output.exists()
    planned={};runs=[]
    for directory in args.run:
        report_path=directory/'ui-route-verification.json';report_bytes=report_path.read_bytes();report=json.loads(report_bytes)
        png_report=directory/'png-verification.json';verified=json.loads(png_report.read_bytes())
        assert report['passed'] and verified['passed'] and report['pngsWritten']==verified['pngCount']
        reference=Path(report['independentReference']);raw=reference.read_bytes()
        assert sha(raw)==report['independentReferenceSha256']
        golden=json.loads(raw);planned['references/'+reference.name]=raw
        for name,digest in golden['inputGoldenSha256'].items():
            data=(ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles'/name).read_bytes();assert sha(data)==digest
            path='goldens/'+name;assert path not in planned or planned[path]==data;planned[path]=data
        runs.append(dict(export=str(directory.resolve()),routeReportSha256=sha(report_bytes),pngReportSha256=sha(png_report.read_bytes()),
                         referencePath='references/'+reference.name,referenceSha256=sha(raw),images=report['actualWindowsTextureCount'],
                         pngCount=verified['pngCount'],pixels=verified['pixels']))
    # Retain the complete older THPS3 CLI source inventory alongside its raster fixture.
    extra=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3SpriteExport.json'
    if extra.exists():planned['goldens/'+extra.name]=extra.read_bytes()
    files=[]
    for relative,data in sorted(planned.items()):
        path=output/relative;path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(data)
        files.append(dict(path=relative,bytes=len(data),sha256=sha(data)))
    manifest=dict(schemaVersion=1,provenance='Byte-exact copies of independent references and their verified input-golden hash chain before catalog promotion',
                  runs=runs,files=files,images=sum(row['images'] for row in runs),pngCount=sum(row['pngCount'] for row in runs),
                  pixels=sum(row['pixels'] for row in runs))
    (output/'snapshot.json').write_text(json.dumps(manifest,indent=2)+'\n')
    print(json.dumps({key:manifest[key] for key in ('images','pngCount','pixels')},indent=2))


if __name__=='__main__':main()

"""Compact complete-decision goldens from the independent PG integer reference."""
import hashlib
import json
from pathlib import Path


def canonical(row):
    fields=[row['clip'],row['requestedPhase'],int(row['mirror']),row['phase'],row['firstKey'],row['nextKey'],
        int(row['wrap']),row['fraction256'],row['orderKey'],row['order'],','.join(map(str,row['components']))]
    lines=['|'.join(map(str,fields))]
    lines.extend('|'.join(map(str,[index,*xy])) for index,xy in enumerate(row['positionsQ8']))
    lines.extend('|'.join(map(str,[item['joint'],item['selector'],item['sourceAngle'],item['targetAngle'],item['sourceRadius256'],
        item['targetRadius256'],item['fraction'],*item['offsetQ8']])) for item in row['decisions'])
    return ('\n'.join(lines)+'\n').encode('ascii')


def main():
    report=json.loads(Path('output/mobile-pg-joint-reference.json').read_text())
    body={row['package']:row for row in json.loads(Path('output/mobile-pg-body-stage/MobilePgBody.json').read_text())['variants']}
    streams=[]
    for h,info in report['streams'].items():
        samples=json.loads(Path('output/mobile-pg-joint-reference',h+'.json').read_text());digest=hashlib.sha256()
        for row in samples:digest.update(canonical(row))
        streams.append(dict(stream=h,representative=info['representative'],samples=len(samples),
            cases=[[row['clip'],row['requestedPhase'],row['mirror']] for row in samples],
            undefined=[[row['clip'],row['requestedPhase'],row['mirror']] for row in info['undefined']],
            canonicalSha256=digest.hexdigest()))
    variants=[dict(package=row['package'],stream=row['stream'],outputPath=body[row['package']]['outputPath']) for row in report['variants']]
    output=dict(schemaVersion=1,streams=streams,variants=variants)
    target=Path('output/mobile-pg-pose-stage/MobilePgPoseJoints.json');target.write_text(json.dumps(output,separators=(',',':'))+'\n')
    print(target,len(target.read_bytes()),len(variants),sum(row['samples'] for row in streams))


if __name__=='__main__':main()

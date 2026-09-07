"""Compact ordered-decision and native-pixel PG pose goldens."""
import hashlib
import json
from pathlib import Path


def canonical(commands):
    rows=[]
    for c in commands:
        values=[c['component'],c['part'],*c['direction'],c['length'],c['bend'],c['extent'],c['angle16'],*c['world'],*c['center'],
            c['variant'],c['metricError'],c.get('orientation'),c.get('cell'),c.get('turn'),int(c['variantMirror']) if c.get('variantMirror') is not None else None,
            c.get('x'),c.get('y'),c.get('width'),c.get('height'),c.get('transform'),c.get('nativeSheetX'),c.get('nativeSheetWidth'),c.get('nativeSheetHeight')]
        rows.append('|'.join('-' if value is None else str(value) for value in values))
    return ('\n'.join(rows)+'\n').encode('ascii')


def main():
    reference=json.loads(Path('output/mobile-pg-body-pose-reference/reference-all.json').read_text())
    body={row['package']:row for row in json.loads(Path('output/mobile-pg-body-stage/MobilePgBody.json').read_text())['variants']}
    result=[]
    for row in reference['variants']:
        views=[]
        for view in row['views']:
            views.append({key:view[key] for key in ('clip','phase','mirror','width','height','rgbaSha256','worldBounds')}|
                dict(state=view.get('state',[0,0,0,0]),commandsSha256=hashlib.sha256(canonical(view['commands'])).hexdigest()))
        result.append(dict(package=row['package'],outputPath=body[row['package']]['outputPath'],mode=row['mode'],views=views,cacheImages=row['cacheImages']))
    out=Path('output/mobile-pg-pose-stage/MobilePgPoseRender.json')
    out.write_text(json.dumps(dict(schemaVersion=1,counts=reference['counts'],variants=result),separators=(',',':'))+'\n')
    print(out,len(out.read_bytes()),reference['counts'])


if __name__=='__main__':main()

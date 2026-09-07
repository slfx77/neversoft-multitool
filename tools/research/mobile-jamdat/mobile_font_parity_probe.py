"""Read-only structural comparison of native mobile fonts with existing FntFile.

Matching exact extents proves a parser reuse opportunity, not the port's native
palette/character-map drawing semantics. Original carriers are never modified.
"""
import hashlib
import json
from pathlib import Path
import struct
import sys

ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT/'tools/research/mobile-native'))
from inspect_ngage_scene import load
from inspect_zodiac_lvc import zodiac_contents


def sha(raw):return hashlib.sha256(raw).hexdigest()


def measure(raw,stride,palette):
    if len(raw)<4:return None
    count=struct.unpack_from('<I',raw)[0]
    if not 0<count<=4096 or 4+stride*count+palette>len(raw):return None
    total=4+stride*count+palette;records=[]
    for index in range(count):
        values=struct.unpack_from('<I'+('i'*((stride//4)-1)),raw,4+stride*index)
        width,height=values[:2]
        if not 0<width<=4096 or not 0<height<=4096:return None
        length=2*width*height+2*((width*height)&1)
        records.append(dict(index=index,nativeFields=list(values),pixelOffset=total,pixelBytes=length))
        total+=length
        if total>len(raw):return None
    return records if total==len(raw) else None


def main():
    _,_,ngage=load();rows=[]
    files=[('ngage',name,raw) for name,raw in ngage.items() if name.lower().endswith('.fnt')]
    contents=zodiac_contents(ROOT/'Sample/Builds/mobile-catalog.json')
    carrier=next(contents.rglob('THSL.dat'));raw=carrier.read_bytes();before=sha(raw)
    for index in range(struct.unpack_from('<I',raw)[0]):
        name,token,offset,length=struct.unpack_from('<64sIII',raw,4+76*index)
        name=name.split(b'\0')[0].decode('ascii')
        if name.lower().endswith('.fnt'):files.append(('zodiac',name,raw[offset:offset+length]))
    for platform,name,raw in files:
        layouts={}
        for label,stride,palette in [('palettedWithAdvance',16,32),('compactWithoutPalette',12,0)]:
            records=measure(raw,stride,palette)
            if records is not None:layouts[label]=records
        rows.append(dict(platform=platform,name=name,length=len(raw),sha256=sha(raw),headerHex=raw[:32].hex(),
            matchingCurrentLayouts=layouts))
    assert len(rows)==15
    assert sum(len(row['matchingCurrentLayouts'].get('palettedWithAdvance',[])) for row in rows)==285
    assert sum(bool(row['matchingCurrentLayouts']) for row in rows)==9
    assert all(bool(row['matchingCurrentLayouts'])==(row['platform']=='ngage') for row in rows)
    assert sha(carrier.read_bytes())==before
    output=dict(ngageSupportedStructures=9,ngageGlyphs=285,zodiacUnmatchedStructures=6,
        existingReader='Core/Formats/Font/FntFile.cs',zodiacCarrierSha256=before,variants=rows,
        conclusion='N-Gage has nine exact existing-layout reuse candidates; five Zodiac structured fonts and icons.fnt need distinct decoding for glyph/icon export. Native palette and character-map semantics are not inferred here.')
    (ROOT/'output/mobile-font-parity-probe.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps({k:v for k,v in output.items() if k!='variants'},indent=2))


if __name__=='__main__':main()

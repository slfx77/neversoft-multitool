"""Independent PG selected-area cache inventory and procedural triangle pixels.

Original typed data was decoded independently before this pass. This reference
implements the statically verified cache inequality; no game code executes.
"""
import collections
import hashlib
import json
import pathlib
import zipfile
from PIL import Image
from pg_scene_render_reference import div, i32, shl, point_bounds
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    census={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    profiles=json.loads(pathlib.Path('output/mobile-pg-scene-profile-bindings.json').read_text())['variants']
    result=[];totals=collections.Counter();output=pathlib.Path('output/mobile-pg-scene-cache-reference');output.mkdir(exist_ok=True)
    for profile in profiles:
        row=census[profile['package']];shapes=[];areas=[];projection=profile['canvas']['projection']
        visibility=None
        with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', row['outputPath']))) as jar:
            for name in jar.namelist():
                if not(name.startswith('res') and name.endswith('.raw')):continue
                raw=jar.read(name)
                for item in read_bundle(raw):
                    if item['id']==profile['visibilityResource']:visibility=list(raw[item['offset']:item['offset']+item['length']])
        assert visibility is not None and len(visibility)==7 and set(visibility)<={0,1}
        assert all('rgbaSha256' not in record for bank in row['imageBanks'] if bank['slot']>=6 for record in bank['images'])
        banks={bank['slot']:bank for bank in row['imageBanks']}
        for area in row['levels']:
            selected=[]
            for layer in range(6):
                if visibility[layer+1]!=1 and profile['imageLoadPolicy']!='all-logical-images':continue
                wanted=set()
                for placed in area['layers'][layer]['placements']:
                    index=placed['definition'];wanted.add(index)
                    definition=row['definitions'][layer]['records'][index]
                    if definition.get('flags',definition.get('rawFlagsAtOffset'))&4:wanted.update((index+1,index+2))
                for slot in (layer,layer+6):
                    bank=banks.get(slot)
                    if bank is None or bank['atlasResource']==-1:continue
                    if profile['imageLoadPolicy']=='all-logical-images':wanted=set(range(len(bank['images'])))
                    assert all(index<len(bank['images']) for index in wanted),(row['package'],slot,wanted)
                    selected.extend(dict(slot=slot,index=index,rgbaSha256=bank['images'][index]['rgbaSha256'])
                        for index in sorted(wanted) if 'rgbaSha256' in bank['images'][index])
            areas.append(dict(area=area['index'],requiredImageRecords=selected))
        for group in row['definitions']:
            for definition in group['records']:
                if not definition.get('flags',0)&8:continue
                layer=group['layer'];index=definition['index'];assert layer==3
                assert row['scales'][8]==row['scales'][9]==256
                points=definition['points'];bounds=point_bounds(points);cached=[]
                if profile['pointChainMode']=='cached-indexed-triangles':
                    divisor=i32(projection*row['scales'][8])>>8
                    projected=[[div(shl(value*10,8),divisor) for value in pair] for pair in points]
                    for segment,(first,last) in enumerate(zip(projected,projected[1:])):
                        width,height=abs(last[0]-first[0]),abs(last[1]-first[1])
                        if not width or not height:
                            cached.append(dict(segment=segment,width=width,height=height,generated=False));continue
                        assert width*height<=4_194_304
                        color=definition['color'];rgba=bytearray(width*height*4)
                        for y in range(height):
                            for x in range(width):
                                oriented=x if last[1]>first[1] else width-1-x
                                if oriented*height+y*width+((width+height)>>1)>=width*height:
                                    offset=(y*width+x)*4;rgba[offset:offset+4]=bytes(color+[255])
                        name=f"{row['package'][:12]}_layer_{layer}_definition_{index}_segment_{segment}.png"
                        Image.frombytes('RGBA',(width,height),bytes(rgba)).save(output/name)
                        cached.append(dict(segment=segment,width=width,height=height,generated=True,file=name,
                            rgbaSha256=hashlib.sha256(rgba).hexdigest(),drawAnchor=36,
                            paletteZeroRgb=[255,0,255],paletteZeroTransparent=True))
                        totals['generatedTriangles']+=1;totals['generatedPixels']+=width*height
                shapes.append(dict(layer=layer,index=index,nativeBounds=bounds,sourcePoints=points,cachedSegments=cached))
        totals['areas']+=len(areas);totals['requiredImageRecords']+=sum(len(a['requiredImageRecords']) for a in areas)
        totals['pointChains']+=len(shapes)
        result.append(dict(package=row['package'],mode=profile['pointChainMode'],projection=projection,
            areas=areas,pointChains=shapes,unusedCachePolicy=profile['unusedImageCachePolicy']))
    (output/'inventory.json').write_text(json.dumps(dict(packages=len(result),counts=dict(totals),variants=result),indent=2))
    print(json.dumps(dict(packages=len(result),counts=dict(totals)),indent=2))


if __name__=='__main__':main()

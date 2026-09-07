"""Independent PG ordered body selection, cache pixels and native viewport PNGs.

Original classes are never executed. Equations are transcribed from retained
component and cache sources, while images come from the independent raw reader.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import zipfile
from PIL import Image

from packed_image_census import image
from pg_pose_joint_reference import sample, i32, mul, div, rounded, trunc8
from p8_pose_body_reference import root, angle16
from resource_census import read_bundle


def sha(raw):return hashlib.sha256(raw).hexdigest()


def route(row,audit):
    whole=audit['proof'][row['normalizedSha256']]['original'][2]
    helpers=[audit['proof'][helper['normalizedSha256']]['original'][2] for helper in row['helpers'] if 'Graphics;' in helper['method'][1]]
    code=helpers[0] if helpers else whole
    apis=[op['ref'] for op in code if op['ref'] and op['op'] in (182,183,184,185)]
    if any(ref[0]=='com/nokia/mid/ui/DirectGraphics' for ref in apis):return 'nokia-cropped'
    if any(ref[1]=='drawRegion' for ref in apis):return 'midp-cropped'
    if any(ref[1]=='setClip' for ref in apis):return 'cached-sheet'
    assert sum(ref[1]=='drawImage' for ref in apis)==4
    return 'cached-cells'


def atlas_images(data,path,mode):
    source=next(row for row in data['resources'] if row['resourceId']==data['resourceBase']+7)
    with zipfile.ZipFile(path) as jar:
        bundle=jar.read(source['archive']);raw=bundle[source['archiveOffset']:source['archiveOffset']+source['length']]
    assert sha(raw)==source['sha256']
    result={};checks=[]
    for atlas in data['atlases']:
        if not atlas['encodedLength']:continue
        start=atlas['imageOffset'];encoded=raw[start:start+atlas['encodedLength']]
        pixels=image(encoded,True);assert pixels['rgbaSha256']==atlas['rgbaSha256']
        base=Image.frombytes('RGBA',(atlas['width'],atlas['height']),pixels['rgba'])
        cropped=[]
        for index,(left,top,right,bottom) in enumerate(atlas['rectangles']):
            cell=base.crop((index*atlas['cellWidth']+left,top,index*atlas['cellWidth']+right+1,bottom+1))
            assert sha(cell.tobytes())==atlas['cells'][index]['rgbaSha256'];cropped.append(cell)
        rotations=[];flip=atlas['mirror']!=0
        for orientation in range(atlas['rotations']):
            turn=orientation//atlas['cellCount'];cell=cropped[orientation%atlas['cellCount']]
            rotated=cell.transpose({1:Image.Transpose.ROTATE_270,2:Image.Transpose.ROTATE_180,3:Image.Transpose.ROTATE_90}[turn]) if turn in (1,2,3) else cell.copy()
            if flip:rotated=rotated.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
            # Independent per-pixel cache equations, rather than Pillow's transform,
            # pin the original row/column direction and order of mirroring.
            procedural=bytearray(rotated.width*rotated.height*4);cellraw=cell.tobytes()
            for y in range(rotated.height):
                for x in range(rotated.width):
                    target_x=rotated.width-x-1 if flip else x
                    sx,sy={1:(y,cell.height-1-x),2:(cell.width-1-x,cell.height-1-y),
                        3:(cell.width-1-y,x)}.get(turn,(x,y))
                    dst=(y*rotated.width+target_x)*4;src=(sy*cell.width+sx)*4
                    procedural[dst:dst+4]=cellraw[src:src+4]
            assert bytes(procedural)==rotated.tobytes()
            rotations.append(rotated)
        sheet_width=sum(item.width for item in rotations);sheet_height=max((item.height for item in rotations),default=0)
        zero=tuple(encoded[5:8])+(0 if atlas['transparent'] else 255,);sheet_x=0
        for orientation,rotated in enumerate(rotations):
            cell=orientation%atlas['cellCount'];turn=orientation//atlas['cellCount'];left,top,right,bottom=atlas['rectangles'][cell]
            width,height=atlas['cellWidth'],atlas['height']
            if turn==1:offset=(top if flip else height-bottom-1,left)
            elif turn==2:offset=(left if flip else width-right-1,height-bottom-1)
            elif turn==3:offset=(height-bottom-1 if flip else top,width-right-1)
            else:offset=(width-right-1 if flip else left,top)
            draw=rotated
            if mode=='cached-sheet':
                padded=Image.new('RGBA',(rotated.width,min(sheet_height,width if turn in (1,3) else height)),zero)
                padded.paste(rotated,(0,0));draw=padded
            key=(atlas['part'],atlas['variant'],orientation)
            result[key]=dict(image=draw,x=offset[0]-(width>>1),y=offset[1]-(height>>1),cell=cell,turn=turn,
                sheetX=sheet_x,sheetWidth=sheet_width,sheetHeight=sheet_height,
                transform=((5,4) if turn==1 else (3,1) if turn==2 else (6,7) if turn==3 else (0,2))[flip])
            checks.append(dict(part=atlas['part'],variant=atlas['variant'],orientation=orientation,
                width=draw.width,height=draw.height,rgbaSha256=sha(draw.tobytes()),
                compositedRgbaSha256=sha(Image.alpha_composite(Image.new('RGBA',draw.size),draw).tobytes())))
            sheet_x+=rotated.width
    return result,checks


def select(data,pose,profile,state=(0,0,0,0)):
    position_x,position_y,camera_x,camera_y=state;positions=pose['positionsQ8'];components={c['index']:c for c in data['components']}
    atlases=collections.defaultdict(list)
    for atlas in data['atlases']:atlases[atlas['part']].append(atlas)
    commands=[];bounds=[position_x,-position_y,position_x,-position_y]
    def vector(pair):return [trunc8(i32(positions[pair[1]][axis]-positions[pair[0]][axis])) for axis in (0,1)]
    def length(pair):
        x,y=vector(pair);return root(i32(mul(x,x)+mul(y,y)))
    for component_id in pose['components']:
        component=components[component_id];pairs=component['pairs'];direction=pairs[0];dx,dy=vector(direction)
        distance=length(direction);bend=extent=0;pair_index=1
        if component['flags']&1:
            bx,by=vector(pairs[pair_index]);bend=length(pairs[pair_index]);pair_index+=1
            if component_id==14:
                if bx<0:bend=-bend
                if bx==0 and pose['mirror']:bend=-bend
            elif i32(mul(bx,dy)-mul(by,dx))>0:bend=-bend
        if component['flags']&2:extent=length(pairs[pair_index])
        first,second=positions[direction[0]],positions[direction[1]]
        world=[i32(rounded(mul(i32(first[0]+second[0]),5),8)+position_x),
            i32(rounded(mul(i32(first[1]+second[1]),5),8)-position_y)]
        if component_id==14:world=[i32(rounded(mul(positions[7][0],10),8)+position_x),i32(rounded(mul(positions[7][1],10),8)-position_y)]
        elif component_id in (8,5):world[1]=i32(profile['feet'][0]['offset']+rounded(mul(positions[14 if component_id==8 else 17][1],10),8)-position_y)
        if component_id!=10:
            bounds=[min(bounds[0],world[0]),min(bounds[1],world[1]),max(bounds[2],world[0]),max(bounds[3],world[1])]
        px,py=profile['projections'];x=px['center']+div(i32(mul(i32(world[0]-camera_x),px['scale'])+px['bias']),px['denominator'])
        y=py['center']-div(i32(mul(i32(world[1]+camera_y),py['scale'])+py['bias']),py['denominator'])
        if profile['screenYAdjustments']:y+=2 if component_id==10 else 1
        chosen=None;best=999999
        for atlas in atlases[component['part']]:
            errors=[distance-atlas['length'],extent-atlas['extent'],bend-atlas['bend']]
            error=i32(sum(mul(value,value) for value in errors))
            if error<best:chosen=atlas;best=error
        angle=angle16(dx,dy)
        item=dict(component=component_id,part=component['part'],direction=[dx,dy],length=distance,bend=bend,extent=extent,
            angle16=angle,world=world,center=[x,y],variant=None if chosen is None else chosen['variant'],metricError=best)
        if chosen and chosen['rotations']:
            orientation=div(i32(mul(5760-angle if chosen['mirror'] else angle,chosen['rotations'])+2880),5760)
            if orientation==chosen['rotations']:orientation=0
            item.update(orientation=orientation,cell=orientation%chosen['cellCount'],turn=orientation//chosen['cellCount'],variantMirror=chosen['mirror']!=0)
        commands.append(item)
    return commands,bounds


def main():
    parser=argparse.ArgumentParser();parser.add_argument('--package-prefix');args=parser.parse_args()
    inventory=json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())['variants']
    drawing=json.loads(Path('output/mobile-pg-body-drawing-audit.json').read_text());drawrows={v['package']:v for v in drawing['variants']}
    bindings={v['package']:v for v in json.loads(Path('output/mobile-pg-body-draw-bindings.json').read_text())['variants']}
    scenes={v['package']:v for v in json.loads(Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    out=Path('output/mobile-pg-body-pose-reference');out.mkdir(exist_ok=True);rows=[];counts=collections.Counter()
    for source in inventory:
        package=source['package']
        if args.package_prefix and not package.startswith(args.package_prefix):continue
        data=json.loads(Path('output/mobile-pg-body-reference',package+'.json').read_text());mode=route(drawrows[package],drawing)
        images,checks=atlas_images(data,source['path'],mode);profile=bindings[package];canvas=scenes[package]['canvas'];views=[]
        for clip in sorted({0,1,7,24,28,52,60,len(data['clipOffsets'])-1}):
            for phase in (0,32768):
                for mirror in (False,True):
                    pose=sample(data,clip,phase,mirror);pose['mirror']=mirror
                    commands,bounds=select(data,pose,profile);png=Image.new('RGBA',(canvas['width'],canvas['height']))
                    for command in commands:
                        if 'orientation' not in command:continue
                        asset=images[(command['part'],command['variant'],command['orientation'])]
                        x,y=command['center'][0]+asset['x'],command['center'][1]+asset['y']
                        png.alpha_composite(asset['image'],(x,y));command.update(x=x,y=y,width=asset['image'].width,height=asset['image'].height,
                            transform=asset['transform'],sourceRgbaSha256=sha(asset['image'].tobytes()))
                        if mode=='cached-sheet':command.update(nativeSheetX=asset['sheetX'],nativeSheetWidth=asset['sheetWidth'],nativeSheetHeight=asset['sheetHeight'])
                    filename=f'{package[:12]}/clip_{clip:02d}_phase_{phase:05d}_mirror_{int(mirror)}.png'
                    target=out/filename;target.parent.mkdir(exist_ok=True);png.save(target)
                    views.append(dict(clip=clip,phase=phase,mirror=mirror,file=filename,width=png.width,height=png.height,
                        rgbaSha256=sha(png.tobytes()),commands=commands,worldBounds=bounds))
        row=dict(package=package,mode=mode,cacheImages=checks,views=views);rows.append(row)
        (out/(package[:12]+'.json')).write_text(json.dumps(row,separators=(',',':'))+'\n')
        counts.update(packages=1,views=len(views),cacheImages=len(checks),cachePixels=sum(c['width']*c['height'] for c in checks),
            pixels=sum(v['width']*v['height'] for v in views),decisions=sum(len(v['commands']) for v in views))
        print(package[:12],mode,len(checks),len(views),flush=True)
    report=dict(counts=dict(counts),variants=rows,limitation='Independent reference; complete source equivalence and production ordered-cell/raster comparison remain separate gates.')
    (out/('reference-'+(args.package_prefix or 'all')+'.json')).write_text(json.dumps(report,separators=(',',':'))+'\n')
    print(json.dumps(dict(counts)))


if __name__=='__main__':main()

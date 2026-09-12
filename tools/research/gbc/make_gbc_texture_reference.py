"""Combine existing independent bitmap and default-sprite goldens for Texture routes.

Existing entries keep their indices; additional source families append.
No application output is consumed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, ROOT, graphics

GOLDENS=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles'


def load(name: str, inputs: dict) -> dict:
    path=GOLDENS/name;data=path.read_bytes();inputs[name]=hashlib.sha256(data).hexdigest()
    return json.loads(data)


def make(title: int) -> dict:
    inputs={};entries=[]
    def add(kind: str,name: str,width: int,height: int,digest: str,**fields) -> None:
        row=dict(index=len(entries),kind=kind,name=name,width=width,height=height,relativePngPath=name+'.png',rgbaSha256=digest,
            bitmapIndex=None,sourceKind=None,sourceMapIndex=None,contextIndex=None,frameIndex=None,sourceFrameIndex=None,clothingIndex=None,
            minimumOamOffsetX=None,minimumOamOffsetY=None,pixelOriginOffsetX=None,pixelOriginOffsetY=None,objectAnchorX=None,objectAnchorY=None,
            tilemapX=None,tilemapY=None,fontSheetIndex=None,paletteStyleIndex=None)
        row.update(fields);entries.append(row)
    if title in (1,2):
        screens=load(f'GbcThps{title}Screens.json',inputs)
        if title==1:
            rom=ROM_PATH.read_bytes();assert hashlib.sha256(rom).hexdigest()==screens['romSha256']
            maps={row['index']:row for row in graphics.thps1_metatile_maps(rom)['records']}
        else:maps={row['index']:row for row in screens['maps']}
        for screen in sorted(screens['screens'],key=lambda row:row['mapIndex']):
            index=screen['mapIndex'];descriptor=maps[index]
            x=descriptor['x_tiles' if title==1 else 'xTiles'];y=descriptor['y_tiles' if title==1 else 'yTiles']
            add('bitmap',f'bitmaps/screen_{index:02d}',screen['width'],screen['height'],screen['rgbaSha256'],
                bitmapIndex=len(entries),sourceKind='static-map',sourceMapIndex=index,tilemapX=x,tilemapY=y)
        if title==2:
            high=load('GbcThps2HighColor.json',inputs)
            add('bitmap','bitmaps/highcolor_title',high['width'],high['height'],high['backgroundRgbaSha256'],
                bitmapIndex=len(entries),sourceKind='high-color',sourceMapIndex=0,tilemapX=0,tilemapY=0)
    else:
        normal=load('GbcThps3Bitmaps.json',inputs)
        for bitmap in normal['bitmaps']:
            add('bitmap',f"bitmaps/screen_{bitmap['index']:02d}",bitmap['width'],bitmap['height'],bitmap['rgba_sha256'],
                bitmapIndex=len(entries),sourceKind='bitmap',sourceMapIndex=bitmap['index'],tilemapX=0,tilemapY=0)
        high=load('GbcThps3HighColor.json',inputs)
        for bitmap in high['bitmaps']:
            add('bitmap','bitmaps/'+bitmap['name'],bitmap['width'],bitmap['height'],bitmap['rgbaSha256'],
                bitmapIndex=len(entries),sourceKind='high-color',sourceMapIndex=bitmap['index'],tilemapX=0,tilemapY=0)
    bitmap_count=len(entries)
    if title==1:
        sprites=load('GbcThps1Sprites.json',inputs)
        for context in sprites['contexts']:
            for frame in context['frames']:
                bounds=frame['layout'];digest=next(row['rgbaSha256'] for row in frame['rasters'] if row['clothing']==0)
                name=f"sprites/{context['name']}/clothing_0/group{frame['group']}_frame{frame['selector']:03d}_palette{frame['paletteAdd']}"
                add('sprite',name,bounds['width'],bounds['height'],digest,sourceKind='source-bound-sprite',contextIndex=context['index'],
                    frameIndex=frame['index'],sourceFrameIndex=frame['selector'],clothingIndex=0,
                    **{key:bounds[key]for key in ('minimumOamOffsetX','minimumOamOffsetY','pixelOriginOffsetX','pixelOriginOffsetY','objectAnchorX','objectAnchorY')})
    elif title==2:
        sprites=load('GbcThps2Sprites.json',inputs)
        for context in sprites['bodyFrames']:
            context_index=context['character']*4+context['mode']
            for frame in context['frames']:
                name=f"sprites/character_{context['character']:02d}_mode_{context['mode']}/clothing_0/frame_{frame['index']:03d}"
                add('sprite',name,frame['width'],frame['height'],frame['rgbaSha256'],sourceKind='source-bound-sprite',contextIndex=context_index,
                    frameIndex=frame['index'],sourceFrameIndex=frame['index'],clothingIndex=0,
                    minimumOamOffsetX=frame['minimumOamOffsetX'],minimumOamOffsetY=frame['minimumOamOffsetY'],
                    pixelOriginOffsetX=frame['pixelAnchorOffsetX'],pixelOriginOffsetY=frame['pixelAnchorOffsetY'],
                    objectAnchorX=-frame['pixelAnchorOffsetX'],objectAnchorY=-frame['pixelAnchorOffsetY'])
        generic=load('GbcThps2GenericSprites.json',inputs)
        frames={frame['frameIndex']:frame for frame in generic['frames']}
        def add_generic(frame_index: int, character: int | None) -> None:
            frame=frames[frame_index];menu=character is None;bounds=frame['sourceBounds']
            raster=next(row for row in generic['rasters'] if row['frameIndex']==frame_index and
                        row['character']==character and row['clothing']==(None if menu else 0))
            name=(f'sprites/generic/menu/frame_{frame_index:03d}' if menu else
                  f'sprites/generic/hud/character_{character:02d}/clothing_0/frame_{frame_index:03d}')
            geometry={} if frame['isEmpty'] else dict(minimumOamOffsetX=bounds['left'],minimumOamOffsetY=bounds['top'],
                pixelOriginOffsetX=bounds['left']-8,pixelOriginOffsetY=bounds['top']-16,
                objectAnchorX=8-bounds['left'],objectAnchorY=16-bounds['top'])
            add('sprite',name,raster['width'],raster['height'],raster['rgbaSha256'],
                sourceKind='source-bound-empty-generic-sprite' if frame['isEmpty'] else 'source-bound-generic-sprite',
                contextIndex=52 if menu else 53+character,frameIndex=frame_index,sourceFrameIndex=frame_index,
                clothingIndex=None if menu else 0,**geometry)
        for frame_index in (3,4,6,7,8):add_generic(frame_index,None)
        for character in range(13):
            for frame_index in (0,1,9,10,11):add_generic(frame_index,character)
        widgets=load('GbcThps2Kind1Widgets.json',inputs)
        for record in widgets['records']:
            index=record['frameIndex'];bounds=record['bounds']
            raster=next(row for row in widgets['rasters'] if row['frameIndex']==index)
            add('sprite',f'sprites/generic/group_1/frame_{index:03d}',bounds['width'],bounds['height'],raster['rgbaSha256'],
                sourceKind='source-bound-kind1-widget',contextIndex=66,frameIndex=index,sourceFrameIndex=index,
                minimumOamOffsetX=bounds['left'],minimumOamOffsetY=bounds['top'],
                pixelOriginOffsetX=bounds['left']-8,pixelOriginOffsetY=bounds['top']-16,
                objectAnchorX=8-bounds['left'],objectAnchorY=16-bounds['top'])
        menus=load('GbcThps2Kind1Menus.json',inputs)
        for record in menus['records']:
            index=record['frameIndex'];bounds=record['sourceBounds'];options=record['family']=='optionsMenu'
            raster=next(row for row in menus['rasters'] if row['frameIndex']==index)
            name=f"sprites/generic/group_1/{'options' if options else 'progress'}/frame_{index:03d}"
            add('sprite',name,bounds['width'],bounds['height'],raster['rgbaSha256'],
                sourceKind='source-bound-kind1-menu',contextIndex=67 if options else 68,frameIndex=index,sourceFrameIndex=index,
                minimumOamOffsetX=bounds['left'],minimumOamOffsetY=bounds['top'],
                pixelOriginOffsetX=bounds['left']-8,pixelOriginOffsetY=bounds['top']-16,
                objectAnchorX=8-bounds['left'],objectAnchorY=16-bounds['top'])
    else:
        sprites=load('GbcThps3Sprites.json',inputs)
        for context in sprites['contexts']:
            for frame in context['frames']:
                raster=next(row for row in frame['rasters'] if row['flip']==0)
                name=f"sprites/group_{context['index']:02d}/default_palette/frame_{frame['index']:04d}"
                add('sprite',name,raster['width'],raster['height'],raster['rgbaSha256'],sourceKind='source-bound-sprite',
                    contextIndex=context['index'],frameIndex=frame['index'],sourceFrameIndex=frame['index'],
                    **{key:raster[key]for key in ('minimumOamOffsetX','minimumOamOffsetY','pixelOriginOffsetX','pixelOriginOffsetY','objectAnchorX','objectAnchorY')})
    sprite_count=len(entries)-bitmap_count
    if title==3:
        text=load('GbcThps3Text.json',inputs)
        # Build each atlas from independently checked raw glyphs and the
        # original-instruction style fixture, checking every glyph hash first.
        from thps3_sprites import palette_words
        for style in text['styles']:
            si=style['index'];colors=palette_words(bytes.fromhex(style['nativePaletteHex'])[1:])[0]
            for sheet in range(2):
                atlas=bytearray(64*64*4)
                for slot,glyph in enumerate(text['glyphs'][sheet*64:(sheet+1)*64]):
                    assert glyph['sheet']==sheet and glyph['codepoint']==slot+32
                    raw=bytes.fromhex(glyph['rawHex']);rgba=bytearray(256)
                    for y in range(8):
                        for x in range(8):
                            color=(raw[y*2]>>(7-x)&1)|(raw[y*2+1]>>(7-x)&1)<<1
                            if color:
                                pixel=bytes([((colors[color]>>bit&31)*255+15)//31 for bit in (0,5,10)]+[255])
                                rgba[(y*8+x)*4:(y*8+x+1)*4]=pixel
                    assert hashlib.sha256(rgba).hexdigest()==glyph['rasters'][si]['rgbaSha256']
                    for y in range(8):
                        at=((slot//8*8+y)*64+slot%8*8)*4
                        atlas[at:at+32]=rgba[y*32:(y+1)*32]
                add('font',f'fonts/sheet_{sheet}_style_{si}',64,64,hashlib.sha256(atlas).hexdigest(),
                    sourceKind=f'source-font-sheet-{sheet}-style-{si}',fontSheetIndex=sheet,paletteStyleIndex=si)
    font_count=len(entries)-bitmap_count-sprite_count
    if title==1:
        extra=load('GbcThps1ExtraScrolling.json',inputs)
        for context in extra['contexts']:
            add('bitmap',f"bitmaps/scrolling_map_{context['mapIndex']:02d}",context['width'],context['height'],
                context['rgbaSha256'],bitmapIndex=bitmap_count+context['selector'],sourceKind='extra-scrolling',
                sourceMapIndex=context['mapIndex'],tilemapX=0,tilemapY=0)
        bitmap_count+=len(extra['contexts'])
        generic=load('GbcThps1GenericSprites.json',inputs)
        for frame in generic['frames']:
            index=frame['frameIndex'];bounds=frame['sourceBounds']
            raster=next(row for row in generic['rasters'] if row['frameIndex']==index)
            add('sprite',f'sprites/generic/group_0/template_04/frame_{index:03d}',bounds['width'],bounds['height'],raster['rgbaSha256'],
                sourceKind='source-bound-group0-sprite',contextIndex=7,frameIndex=index,sourceFrameIndex=index,
                minimumOamOffsetX=bounds['left'],minimumOamOffsetY=bounds['top'],
                pixelOriginOffsetX=bounds['left']-8,pixelOriginOffsetY=bounds['top']-16,
                objectAnchorX=8-bounds['left'],objectAnchorY=16-bounds['top'])
        sprite_count+=len(generic['frames'])
        template2=load('GbcThps1Template2Sprites.json',inputs)
        for frame in template2['frames']:
            index=frame['frameIndex'];bounds=frame['sourceBounds']
            raster=next(row for row in template2['rasters'] if row['frameIndex']==index)
            add('sprite',f'sprites/generic/group_0/template_02/frame_{index:03d}',bounds['width'],bounds['height'],raster['rgbaSha256'],
                sourceKind='source-bound-group0-sprite',contextIndex=8,frameIndex=index,sourceFrameIndex=index,
                minimumOamOffsetX=bounds['left'],minimumOamOffsetY=bounds['top'],
                pixelOriginOffsetX=bounds['left']-8,pixelOriginOffsetY=bounds['top']-16,
                objectAnchorX=8-bounds['left'],objectAnchorY=16-bounds['top'])
        sprite_count+=len(template2['frames'])
    assert len({row['name']for row in entries})==len(entries)
    return dict(schemaVersion=1,title=title,provenance='Independent ROM/Python/native-backed bitmap and default sprite goldens; additional source families append without shifting existing indices; generic sprite pixels are original-code/source-derived with no native raster claim; no C# render/manifest is consumed',
        inputGoldenSha256=inputs,bitmapCount=bitmap_count,spriteFrameCount=sprite_count,fontAtlasCount=font_count,
        formatLabel=f'THPS{title} GBC images ({bitmap_count} backgrounds, {sprite_count} sprite frames'+(f', {font_count} font atlases' if font_count else '')+')',
        pixels=sum(row['width']*row['height']for row in entries),entries=entries)


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-integration')
    ap.add_argument('--title',type=int,choices=(1,2,3));args=ap.parse_args();args.output.mkdir(parents=True,exist_ok=True)
    for title in (args.title,) if args.title else (1,2,3):
        report=make(title);(args.output/f'GbcThps{title}Textures.json').write_text(json.dumps(report,separators=(',',':'))+'\n')
        print(json.dumps(dict(title=title,entries=len(report['entries']),bitmaps=report['bitmapCount'],sprites=report['spriteFrameCount'],pixels=report['pixels'])))


if __name__=='__main__':main()

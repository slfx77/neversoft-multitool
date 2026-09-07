"""Whole-resource PG video applicability census; static originals only.

Joins verified scene/body/graph schemas and closes remaining fonts/menu/gameplay
tables. Every residual table keeps its literal source loader and field consumers.
"""
import collections
import json
from pathlib import Path
import re
import struct
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT/'tools/research/mobile-later-j2me'))
from p8_canvas_audit import class_file
from media_api_census import utf8_constants
from resource_census import read_bundle, identify, inspect_strings
from pg_animation_graph_reference import sha, canonical, Cursor


def ints(raw):
    assert len(raw)%4==0
    return list(struct.unpack('>'+'i'*(len(raw)//4),raw))


def menu(raw):
    values=ints(raw); offset=0; rows=[]
    while offset<len(values):
        count=values[offset+2]; length=4+(count+2)*4
        assert 0<=count and offset+length<=len(values)
        rows.append(dict(integerOffset=offset,itemCount=count,values=values[offset:offset+length]));offset+=length
    assert offset==len(values)
    return dict(records=rows)


def glyphs(raw, palette_count):
    flags,width,height,fmt,reserved,count=struct.unpack_from('>HHHBBB',raw)
    assert flags==4 and fmt==24 and reserved==0 and raw[9:13]==b'\x01\0\0\0'
    offset=13; rows=[]
    for index in range(count):
        x,y,right,bottom,image_index,reserved,length=struct.unpack_from('>6BH',raw,offset);offset+=8
        assert reserved==0 and image_index==index
        encoded=raw[offset:offset+length];offset+=length;assert len(encoded)==length
        w,h=width-right,height-bottom;assert 0<w<=width and 0<h<=height and x<=width and y<=height
        commands=int.from_bytes(encoded[:2],'big');assert commands>0 and 2+commands*2<=len(encoded)
        operations=encoded[2:2+commands];sizes=encoded[2+commands:2+commands*2]
        assert sizes[-1]==0 and 0 not in sizes[:-1]
        position=2+commands*2; pixels=[]
        for number,(op,size) in enumerate(zip(operations,sizes)):
            if size==0: assert number==commands-1;break
            assert op in (0,1)
            stored=size if op==0 else 1;assert position+stored<=len(encoded)
            values=encoded[position:position+stored];position+=stored
            pixels.extend(values if op==0 else values*size)
        assert position==len(encoded) and len(pixels)==w*h and max(pixels)<palette_count
        rows.append(dict(index=index,x=x,y=y,width=w,height=h,encodedLength=length,indexSha256=sha(bytes(pixels))))
    assert offset==len(raw)
    return dict(width=width,height=height,glyphs=rows,decodedPixels=sum(r['width']*r['height'] for r in rows))


def url_table(raw):
    c=Cursor(raw);flags=c.u8();count=(flags>>4)&7;localized=bool(flags&128);rows=[]
    for _ in range(count):
        locale=c.take(2).decode('ascii');values=[c.take(c.u8()).decode('latin1') for _ in range(3 if localized else 2)]
        rows.append(dict(locale=locale,strings=values))
    shared=c.take(c.u8()).decode('latin1') if count and not localized else None
    assert c.offset==len(raw)
    return dict(flags=flags,localizedUrl=localized,records=rows,sharedUrl=shared)


def main():
    rows=json.loads((ROOT/'output/mobile-pg-animation-graph-census.json').read_text())['variants']
    scenes={r['package']:r for r in json.loads((ROOT/'output/mobile-pg-scene-census.json').read_text())['variants']}
    bodies={r['package']:r for r in json.loads((ROOT/'output/mobile-pg-body-census.json').read_text())['variants']}
    totals=collections.Counter();variants=[];proofs={}
    for row in rows:
        package=row['package'];path=ROOT/row['path'];assert sha(path.read_bytes())==package
        resources={};metadata={};classes={};loose=[];media=[];literal_calls=collections.defaultdict(list)
        with zipfile.ZipFile(path) as jar:
            assert jar.testzip() is None
            for name in jar.namelist():
                if name.endswith('/'):continue
                raw=jar.read(name)
                if re.fullmatch(r'res[0-9]*\.raw',name):
                    for e in read_bundle(raw):
                        rid=e['id'];assert rid not in resources
                        resources[rid]=raw[e['offset']:e['offset']+e['length']]
                        metadata[rid]=dict(**e,archive=name,sha256=sha(resources[rid]))
                    totals['bundles']+=1;continue
                if name.endswith('.class'):
                    constants=utf8_constants(raw);methods=class_file(raw);classes[name[:-6]]=(sha(raw),methods)
                    video=[s for s in constants if 'VideoControl' in s or s.lower().startswith('video/')]
                    assert not video,(package,name,video)
                    calls=[dict(method=m[:2],offset=o['offset'],target=o['ref']) for m in methods for o in m[2]
                        if o['ref'] and (o['ref'][0].startswith('javax/microedition/media/')
                        or o['ref'][0].startswith('com/nokia/mid/sound/'))]
                    if calls:media.append(dict(entry=name,sha256=sha(raw),calls=calls,
                        mimeConstants=sorted({s for s in constants if s.startswith('audio/')})))
                    totals['classes']+=1;continue
                kind=identify(raw);detail=None
                if name=='table.raw':
                    assert int.from_bytes(raw[:4],'big')==len(raw)-4 and len(raw)%2==0
                    kind='bundle-routing-table';detail=dict(pairs=list(zip(raw[4::2],raw[5::2])))
                elif re.fullmatch(r'sr(?:_[a-z]+)?\.ini',name):kind='language-strings';detail=dict(strings=inspect_strings(raw,False))
                elif name=='url.dat':kind='localized-browser-link-table';detail=url_table(raw)
                elif name=='META-INF/MANIFEST.MF':raw.decode('utf-8');kind='MIDlet-text-metadata'
                elif name in ('retail by piguro.ini','.timestamp'):kind='distribution-text-metadata';detail=dict(text=raw.decode('utf-8'))
                else:assert kind in ('png','midi'),(package,name,kind)
                loose.append(dict(name=name,length=len(raw),sha256=sha(raw),kind=kind,detail=detail));totals['loose-'+kind]+=1
        owner=row['source']['resource']['target'][0]
        for cls,(class_hash,methods) in classes.items():
            for m in methods:
                for at,o in enumerate(m[2]):
                    if at==0 or m[2][at-1]['literal'] is None or not o['ref'] or o['ref'][0]!=owner:continue
                    if o['ref'][2] not in ('(I)[B','(I)[S','(I)[I','(I)Ljava/io/DataInputStream;','(I)I'):continue
                    rid=m[2][at-1]['literal'];following=m[2][at+1] if at+1<len(m[2]) else None
                    destination=following['ref'] if following and following['op'] in (179,181) else None
                    key=sha(canonical(m));proofs.setdefault(key,m)
                    consumers=[]
                    if destination:
                        for c in methods:
                            if any(i['ref']==destination and i['op'] in (178,180) for i in c[2]):
                                h=sha(canonical(c));proofs.setdefault(h,c);consumers.append(dict(method=c[:2],sha256=h))
                    literal_calls[rid].append(dict(sourceClass=cls+'.class',sourceSha256=class_hash,method=m[:2],offset=o['offset'],
                        target=o['ref'],destination=destination,sourceMethodSha256=key,fieldConsumers=consumers))
        coverage={};details={}
        def mark(rid,role,detail=None):
            assert rid in resources,(package,rid,role);coverage[rid]=role
            if detail is not None:details[rid]=detail
        for rid,e in metadata.items():
            if e['format'] in ('png','midi','smaf','empty'):mark(rid,e['format'])
            elif e['type']==2:mark(rid,'verified-nokia-ota')
        for e in bodies[package]['resources']:mark(e['resourceId'],'verified-rider-'+str(e['resourceId']-bodies[package]['resourceBase']))
        mark(row['resource']['id'],'verified-action-graph')
        scene=scenes[package]
        for call in scene['sourceCalls']+scene['imageBankCalls']:mark(call['resourceId'],'verified-scene-directory')
        mark(scene['imageBankCalls'][1]['resourceId']+1,'verified-layer-visibility')
        for area in scene['levels']:
            for layer in area['layers']:
                if layer['resourceId']!=-1:mark(layer['resourceId'],'verified-scene-placements')
        for bank in scene['imageBanks']:
            for key in ('atlasResource','offsetsResource'):
                if bank[key]!=-1:mark(bank[key],'verified-scene-'+key)
        registry_id=row['resource']['id']+2;registry=ints(resources[registry_id]);assert registry[0]==len(registry) and len(registry) in (1,11)
        mark(registry_id,'font-registry',dict(values=registry));mark(registry_id-1,'menu-integer-records',menu(resources[registry_id-1]))
        if len(registry)==11:
            assert registry[1]==655872
            glyph_id,palette_id=registry[2:4];palette=resources[palette_id]
            assert len(palette)==1+(palette[0]+1)*3
            mark(palette_id,'bitmap-font-palette',dict(colors=palette[0]+1,rgbHex=palette[1:].hex()))
            font=glyphs(resources[glyph_id],palette[0]+1);assert len(font['glyphs'])==registry[6]
            mark(glyph_id,'bitmap-font-glyphs',font)
            charmap=resources[28];c=Cursor(charmap);reg=c.s32();text=c.take(c.u16()).decode('utf-8');metrics=list(c.take(4))
            assert c.offset==len(charmap) and reg==1 and len(text)<=len(font['glyphs'])
            mark(28,'bitmap-font-character-metrics',dict(registryIndex=reg,characters=text,metrics=metrics))
        residual=set(resources)-set(coverage)
        for rid in sorted(residual):
            raw=resources[rid];calls=literal_calls[rid];assert calls,(package,rid,'missing source')
            descriptors={c['target'][2] for c in calls}
            if rid==17:
                assert raw in (b'en',b'enfritdees');role='locale-codes';detail=dict(codes=[raw[i:i+2].decode('ascii') for i in range(0,len(raw),2)])
            elif '(I)[I' in descriptors:
                role='source-consumed-gameplay-integer-table';detail=dict(values=ints(raw))
            elif '(I)[S' in descriptors:
                assert len(raw)%2==0;role='source-consumed-gameplay-short-table';detail=dict(values=list(struct.unpack('>'+'h'*(len(raw)//2),raw)))
            else:
                assert '(I)[B' in descriptors and len(raw)==87
                role='action-name-triplets';detail=dict(triplets=[list(struct.unpack('3b',raw[i:i+3])) for i in range(0,len(raw),3)])
            mark(rid,role,detail)
        assert coverage.keys()==resources.keys()
        totals.update(coverage.values());totals['bundled-resources']+=len(resources)
        variants.append(dict(package=package,path=row['path'],classes={k:v[0] for k,v in classes.items()},
            resources=[dict(**metadata[rid],role=coverage[rid],detail=details.get(rid),source=literal_calls.get(rid)) for rid in sorted(resources)],
            loose=loose,media=media))
    target=ROOT/'output/mobile-pg-video-resource-audit.json'
    target.write_text(json.dumps(dict(packages=len(variants),counts=dict(totals),variants=variants,sourceProof=proofs),indent=2)+'\n')
    print(json.dumps(dict(packages=len(variants),counts=dict(totals),outputBytes=target.stat().st_size),indent=2))


if __name__=='__main__':main()

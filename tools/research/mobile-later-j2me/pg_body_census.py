"""Independent PG body/pose/clip asset census from exact source-bound resources.

Decodes packed images and pose fields without executing original classes. The
fixed PG clip header and per-variant mirror byte deliberately differ from P8.
"""
import collections
import hashlib
import json
from pathlib import Path
import struct
import zipfile

from packed_image_census import image
from resource_census import read_bundle


def sha(raw): return hashlib.sha256(raw).hexdigest()
def canonical(value): return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()
def signed(value): return value - 256 if value >= 128 else value


class Cursor:
    def __init__(self, raw, offset=0): self.raw, self.offset = raw, offset
    def take(self, size):
        assert 0 <= size <= len(self.raw) - self.offset
        raw = self.raw[self.offset:self.offset+size]; self.offset += size; return raw
    def byte(self): return self.take(1)[0]
    def word(self): return int.from_bytes(self.take(2), 'big')
    def end(self): assert self.offset == len(self.raw), (self.offset, len(self.raw))


def reference(row):
    loader = row['loaderCandidates'][0]; assert len(loader['calls']) == 9
    base = loader['calls'][0]['resourceId']
    assert [call['resourceId'] - base for call in loader['calls']] == [0, 1, 3, 2, 4, 5, 6, 7, 8]
    resources, provenance = {}, []
    with zipfile.ZipFile(row['path']) as jar:
        assert sha(jar.read(loader['sourceClass'])) == loader['sourceSha256']
        for name in jar.namelist():
            if not name.startswith('res') or not name.endswith('.raw'): continue
            raw = jar.read(name)
            for entry in read_bundle(raw):
                rid = entry['id']
                if not base <= rid <= base + 8: continue
                assert rid not in resources
                blob = raw[entry['offset']:entry['offset']+entry['length']]; resources[rid] = blob
                provenance.append(dict(resourceId=rid, archive=name, archiveOffset=entry['offset'], length=len(blob), sha256=sha(blob)))
    assert len(resources) == 9
    hierarchy, lengths = Cursor(resources[base]), Cursor(resources[base+1])
    joints, radial_bits, explicit = [], 0, 0
    for index in range(25):
        parent, mirror = signed(hierarchy.byte()), signed(hierarchy.byte())
        maximum = lengths.word() if parent == -1 else lengths.byte()
        bits = maximum.bit_length()-1 if mirror == -1 else 0
        assert -1 <= parent < index and -1 <= mirror < index
        assert mirror != -1 or bits > 0
        joints.append(dict(index=index, parent=parent, mirror=mirror, maximum=maximum,
            explicitIndex=explicit if mirror == -1 else None, radialOffset=radial_bits if mirror == -1 else None, radialBits=bits))
        if mirror == -1: explicit += 1
        radial_bits += bits
    hierarchy.end(); lengths.end(); assert explicit == 23
    # These exact resource families are independently checked against caller code
    # by pg_body_source_inventory; do not use this census as a runtime detector.
    angle_width = row['evaluator']['angleBits']
    angle_bytes = (explicit * angle_width + 7)//8
    stride = angle_bytes + (radial_bits + 7)//8
    assert stride == row['evaluator']['frameBytes']
    raw_poses = resources[base+4]; assert len(raw_poses) % stride == 0, (row['package'], angle_width, stride, len(raw_poses))
    poses = []
    for offset in range(0, len(raw_poses), stride):
        raw = raw_poses[offset:offset+stride]; value = int.from_bytes(raw, 'big')
        def bits(start, count): return (value >> (stride*8-start-count)) & ((1<<count)-1)
        codes = [dict(joint=j['index'], angle=bits(j['explicitIndex']*angle_width,angle_width),
            radial=bits(angle_bytes*8+j['radialOffset'],j['radialBits'])) for j in joints if j['mirror']==-1]
        poses.append(dict(index=offset//stride, offset=offset, sha256=sha(raw), codes=codes))
    raw_offsets = resources[base+5]; assert len(raw_offsets) % 2 == 0
    offsets = list(struct.unpack('>'+'H'*(len(raw_offsets)//2),raw_offsets))
    clips, end = [], 0
    for offset in sorted(set(offsets)):
        assert offset == end
        cursor = Cursor(resources[base+6], offset)
        flags, count, duration = cursor.byte(), cursor.byte(), signed(cursor.byte())
        coefficient = int.from_bytes(cursor.take(2),'little',signed=True)
        mode = flags & 15; assert mode in (0,1,2) and count>0
        keys=[]
        for index in range(count):
            key_offset=cursor.offset; pose=cursor.word();phase=cursor.word();assert pose<len(poses)
            selectors=cursor.take(12) if mode==0 or index!=count-1 else b''
            keys.append(dict(index=index,offset=key_offset,pose=pose,phase=phase,selectors=selectors.hex()))
        end=cursor.offset
        clips.append(dict(offset=offset,length=end-offset,sha256=sha(resources[base+6][offset:end]),flags=flags,mode=mode,
            durationUnits50Ms=duration,speedCoefficient=coefficient,keys=keys,
            nonmonotonic=any(b['phase']<a['phase'] for a,b in zip(keys,keys[1:]))))
    assert end==len(resources[base+6])
    lookup=Cursor(resources[base+2]);directory=[lookup.word() for _ in range(24)];components=[]
    for index in range(18):
        offset=lookup.offset;part,flags=lookup.byte(),lookup.byte();assert part<12 and flags<4
        pairs=[]
        for _ in range(1+bool(flags&1)+bool(flags&2)):
            pair=[lookup.byte(),lookup.byte()];assert max(pair)<25;pairs.append(pair)
        components.append(dict(index=index,offset=offset,part=part,flags=flags,pairs=pairs))
    lookup.end()
    atlas_cursor=Cursor(resources[base+7]);groups=[];atlases=[]
    for part in range(12):
        metric=Cursor(resources[base+3],directory[part*2]);count=signed(metric.byte());assert count>=0
        groups.append(dict(part=part,metricOffset=directory[part*2],unusedSecondOffset=directory[part*2+1],count=count))
        for variant in range(count):
            metric_offset=metric.offset
            rotations,cells=signed(metric.byte()),signed(metric.byte())
            length=metric.word();bend=signed(metric.byte());extent=metric.byte();flip=signed(metric.byte())
            assert cells>=0 and rotations>=0
            record_offset=atlas_cursor.offset
            rectangles=[list(atlas_cursor.take(4)) for _ in range(cells)]
            encoded_length=atlas_cursor.word();image_offset=atlas_cursor.offset;raw=atlas_cursor.take(encoded_length)
            record=dict(part=part,variant=variant,metricOffset=metric_offset,rotations=rotations,cellCount=cells,
                length=length,bend=bend,extent=extent,mirror=flip,recordOffset=record_offset,imageOffset=image_offset,
                encodedLength=encoded_length,rectangles=rectangles,cells=[])
            if raw:
                assert cells>0
                decoded=image(raw,include_pixels=True);rgba=decoded.pop('rgba');cell_width=decoded['width']//cells
                assert cell_width>0
                record.update(decoded);record['cellWidth']=cell_width
                for index,(left,top,right,bottom) in enumerate(rectangles):
                    assert 0<=left<=right<cell_width and 0<=top<=bottom<decoded['height']
                    width,height=right+1-left,bottom+1-top
                    pixels=b''.join(rgba[((top+y)*decoded['width']+index*cell_width+left)*4:((top+y)*decoded['width']+index*cell_width+left+width)*4] for y in range(height))
                    record['cells'].append(dict(index=index,width=width,height=height,rgbaSha256=sha(pixels)))
            atlases.append(record)
    atlas_cursor.end()
    order_cursor=Cursor(resources[base+8]);order_count=order_cursor.byte();component_count=order_cursor.byte();assert component_count==18
    orders=[]
    for _ in range(order_count):
        index=order_cursor.byte();values=list(order_cursor.take(component_count))
        assert index<order_count and all(item<18 for item in values)
        orders.append(dict(index=index,components=values))
    transition_count=order_cursor.byte();transitions=[]
    for clip in range(transition_count):
        count=order_cursor.byte();records=[list(order_cursor.take(2)) for _ in range(count)]
        assert all(order<order_count for _,order in records)
        transitions.append(dict(clip=clip,records=records))
    order_cursor.end();assert transition_count==len(offsets)
    return dict(package=row['package'],resourceBase=base,resources=sorted(provenance,key=lambda r:r['resourceId']),
        joints=joints,angleBits=angle_width,frameBytes=stride,radialBits=radial_bits,poses=poses,clipOffsets=offsets,
        clips=clips,components=components,groups=groups,atlases=atlases,orders=orders,orderTransitions=transitions)


def main():
    source=json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())
    root=Path('output/mobile-pg-body-reference');root.mkdir(exist_ok=True)
    rows=[];totals=collections.Counter()
    for row in source['variants']:
        data=reference(row);encoded=canonical(data);(root/(row['package']+'.json')).write_bytes(encoded)
        atlases=data['atlases'];summary=dict(package=row['package'],resourceBase=data['resourceBase'],typedSha256=sha(encoded),
            frameBytes=data['frameBytes'],angleBits=data['angleBits'],joints=data['joints'],poses=len(data['poses']),
            clipReferences=len(data['clipOffsets']),clips=len(data['clips']),keys=sum(len(c['keys']) for c in data['clips']),
            atlases=len(atlases),nonemptyAtlases=sum(bool(a['encodedLength']) for a in atlases),cells=sum(len(a['cells']) for a in atlases),
            atlasPixels=sum(a.get('width',0)*a.get('height',0) for a in atlases),
            cellPixels=sum(c['width']*c['height'] for a in atlases for c in a['cells']),
            nonmonotonicClips=[c['offset'] for c in data['clips'] if c['nonmonotonic']],
            modes=dict(collections.Counter(c['mode'] for c in data['clips'])),
            mirroredVariants=sum(a['mirror']!=0 for a in atlases),resources=data['resources'])
        rows.append(summary)
        totals.update({k:summary[k] for k in ('poses','clipReferences','clips','keys','atlases','nonemptyAtlases','cells','atlasPixels','cellPixels','mirroredVariants')})
    output=dict(packages=len(rows),totals=dict(totals),profiles=dict(collections.Counter(str(r['angleBits'])+'/'+str(r['frameBytes']) for r in rows)),variants=rows)
    Path('output/mobile-pg-body-census.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps({k:v for k,v in output.items() if k!='variants'},indent=2))


if __name__=='__main__':main()

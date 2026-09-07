"""Independent PG selected-clip joint/order reference using native integer math.

PG adds rounding constants and truncates some signed shifts differently from P8.
This reference keeps those operations explicit, preserving authored key order.
"""
import collections
import hashlib
import json
from pathlib import Path


def i32(value): return (value + 2**31) % 2**32 - 2**31
def mul(a,b): return i32(a*b)
def div(a,b):
    if b == 0: raise ValueError('Undefined native interpolation denominator')
    return i32(abs(a)//abs(b)*(-1 if (a<0)!=(b<0) else 1))
def trunc8(value): return i32(-(i32(-value)>>8)) if value<0 else value>>8
def rounded(value,bits): return i32(value+(1<<(bits-1)))>>bits


def sin(angle):
    while angle>180: angle-=360
    while angle<-180: angle+=360
    if angle>135:return sin(180-angle)
    if angle>45:return cos(angle-90)
    if angle<-135:return -sin(angle+180)
    if angle<-45:return -cos(angle+90)
    x=mul(angle,143)>>3
    t=rounded(div(mul(rounded(mul(x,x),11),x),3),10)
    u=rounded(div(mul(rounded(mul(t,x),12),x),5),10)
    return i32(x-t+u)


def cos(angle):
    while angle>180:angle-=360
    while angle<-180:angle+=360
    if angle>135:return -cos(180-angle)
    if angle>45:return sin(90-angle)
    if angle<-135:return -cos(angle+180)
    if angle<-45:return sin(90+angle)
    x=mul(angle,143)>>3;t=rounded(mul(x,x),11)
    return i32(1024-t+rounded(mul(rounded(div(mul(t,x),3),10),x),12))


def sample(data,clip_id,requested_phase,mirror=False):
    clip=next(item for item in data['clips'] if item['offset']==data['clipOffsets'][clip_id]);mode=clip['mode']
    if mode not in (0,2):raise ValueError('Unverified native phase mode')
    phase=requested_phase%65536 if mode==0 else max(0,min(65535,requested_phase))
    keys=clip['keys'];logical_count=len(keys)+(mode==0);selected=0;search=1
    while search<logical_count-1:
        if phase>=keys[search]['phase']:selected=search;search+=1
        else:search=logical_count*2;break
    wrap=mode==0 and search==logical_count-1;next_index=0 if wrap else selected+1
    first,second=keys[selected],keys[next_index]
    fraction=div(i32((phase-first['phase'])<<8),(65535 if wrap else second['phase'])-first['phase'])
    order_key=selected
    if fraction&128:order_key=0 if wrap else selected+1
    order=0
    for key,index in data['orderTransitions'][clip_id]['records']:
        if i32(key<<16)<=i32(order_key<<16):order=index
    source={item['joint']:item for item in data['poses'][first['pose']]['codes']}
    target={item['joint']:item for item in data['poses'][second['pose']]['codes']}
    selectors=[int(value,16) for value in first['selectors']];positions=[];decisions=[]
    for joint in data['joints']:
        parent=positions[joint['parent']] if joint['parent']!=-1 else [0,0]
        if joint['mirror']!=-1:
            prior=positions[joint['mirror']];positions.append([i32(parent[axis]*2-prior[axis]) for axis in (0,1)]);continue
        index=joint['index'];maximum=joint['maximum'];selector=selectors[joint['explicitIndex']]
        a=(source[index]['angle']*(1<<(8-data['angleBits']))*360)>>8
        b=(target[index]['angle']*(1<<(8-data['angleBits']))*360)>>8
        r=div(source[index]['radial']<<8,(1<<joint['radialBits'])-1)
        s=div(target[index]['radial']<<8,(1<<joint['radialBits'])-1)
        mode=selector&7;t=fraction
        if mode in (1,6):t=mul(t,t)>>8
        elif mode in (2,7):t=i32(256-(mul(i32(256-t),i32(256-t))>>8))
        elif mode==3:t=0
        elif mode==4:t=256
        if mode<=4:
            delta=b-a
            if selector&8:
                while -180<delta<0 or delta<-360:delta+=360
                while 0<delta<180 or delta>360:delta-=360
            else:
                while delta<-180:delta+=360
                while delta>180:delta-=360
            angle=i32(a+trunc8(mul(delta,t)))
            radius=trunc8(mul(maximum,i32(r+trunc8(mul(s-r,t)))))
            offset=[rounded(mul(trig(angle),radius),2) for trig in (sin,cos)]
        else:
            first_xy=[rounded(mul(mul(trig(a),r),maximum),10) for trig in (sin,cos)]
            second_xy=[rounded(mul(mul(trig(b),s),maximum),10) for trig in (sin,cos)]
            offset=[i32(first_xy[axis]+mul(rounded(i32(second_xy[axis]-first_xy[axis]),8),t)) for axis in (0,1)]
        positions.append([i32(parent[axis]+offset[axis]) for axis in (0,1)])
        decisions.append(dict(joint=index,selector=selector,sourceAngle=a,targetAngle=b,sourceRadius256=r,targetRadius256=s,fraction=t,offsetQ8=offset))
    if mirror:positions=[[i32(-x),y] for x,y in positions]
    return dict(phase=phase,firstKey=selected,nextKey=next_index,wrap=wrap,fraction256=fraction,orderKey=order_key,
        order=order,components=next(item['components'] for item in data['orders'] if item['index']==order),
        positionsQ8=positions,decisions=decisions)


def main():
    census=json.loads(Path('output/mobile-pg-body-census.json').read_text())['variants'];streams={};rows=[]
    root=Path('output/mobile-pg-joint-reference');root.mkdir(exist_ok=True)
    for row in census:
        data=json.loads(Path('output/mobile-pg-body-reference',row['package']+'.json').read_text())
        stream=hashlib.sha256(json.dumps({key:data[key] for key in ('joints','angleBits','poses','clipOffsets','clips','orders','orderTransitions')},sort_keys=True,separators=(',',':')).encode()).hexdigest()
        if stream in streams:
            rows.append(dict(package=row['package'],stream=stream));continue
        samples=[];undefined=[]
        for clip_id,offset in enumerate(data['clipOffsets']):
            clip=next(item for item in data['clips'] if item['offset']==offset)
            phases={-1,0,65535,65536}|{key['phase'] for key in clip['keys']}
            phases|={(a['phase']+b['phase'])//2 for a,b in zip(clip['keys'],clip['keys'][1:]) if b['phase']>a['phase']}
            for phase in sorted(phases):
                for mirror in (False,True):
                    try:samples.append(dict(clip=clip_id,requestedPhase=phase,mirror=mirror,**sample(data,clip_id,phase,mirror)))
                    except ValueError as error:undefined.append(dict(clip=clip_id,requestedPhase=phase,mirror=mirror,error=str(error)))
        encoded=json.dumps(samples,sort_keys=True,separators=(',',':')).encode();(root/(stream+'.json')).write_bytes(encoded)
        streams[stream]=dict(representative=row['package'],angleBits=data['angleBits'],samples=len(samples),undefined=undefined,
            sha256=hashlib.sha256(encoded).hexdigest(),maxAbsCoordinate=max(abs(value) for row in samples for xy in row['positionsQ8'] for value in xy))
        rows.append(dict(package=row['package'],stream=stream));print(row['package'][:12],len(samples),'samples',len(undefined),'undefined',flush=True)
    output=dict(packages=len(rows),streams=streams,variants=rows,limitation='Independent native-math reference; complete source-equivalence and production comparison remain separate gates.')
    Path('output/mobile-pg-joint-reference.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps(dict(packages=len(rows),streams=len(streams),samples=sum(row['samples'] for row in streams.values()),undefined=sum(len(row['undefined']) for row in streams.values()))))


if __name__=='__main__':main()

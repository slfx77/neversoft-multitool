"""Independent NumPy PG action-clock/motion reference, all native milliseconds.

The dense history admits one controller update per integer millisecond. Sparse
histories are retained separately because native advancement is history-sensitive.
Original bytecode is never executed.
"""
import collections
import json
from pathlib import Path
import numpy as np

from pg_animation_graph_reference import ROOT, sha, canonical


def i32(value): return np.asarray(value).astype(np.int32)
def div(a,b):
    a,b=np.asarray(a,dtype=np.int64),np.asarray(b,dtype=np.int64)
    assert np.all(b!=0)
    return i32(np.where((a<0)!=(b<0),-1,1)*(np.abs(a)//np.abs(b)))


def durations(graph,body,action,speed):
    clips={c['offset']:c for c in body['clips']}
    ids=graph['clipIds'][action['nativeBytes'][2]:action['nativeBytes'][2]+action['nativeBytes'][3]]
    result=[];total=np.int32(0)
    for clip in ids:
        c=clips[body['clipOffsets'][clip]];base=np.int32(c['durationUnits50Ms']*50)
        factor=i32(i32(c['speedCoefficient']*(speed-1))*np.int32(64))>>10
        duration=int(i32(base+(i32(factor*base)>>16)))
        total=i32(total+base);total=i32(total+(i32(factor*total)>>16))
        result.append(dict(clipId=clip,clipOffset=c['offset'],baseDuration=int(base),speedCoefficient=c['speedCoefficient'],
            adjustmentFactor=int(factor),duration=duration,mode=c['mode']))
    assert result and all(r['duration']>0 for r in result) and total>0
    return int(total),result


def motion(graph,action,speed,elapsed,duration):
    elapsed=i32(elapsed);zeros=np.zeros(elapsed.shape,dtype=np.int32)
    count=action['nativeBytes'][4];start=action['nativeShorts'][0]
    if action['flags']&32:count>>=1
    if count==0:return zeros,zeros,zeros
    assert count>=2
    phase=div(i32(elapsed<<16),duration)
    def track(first):
        keys=graph['motionKeys'][first:first+count];assert len(keys)==count
        left=np.full(elapsed.shape,count-1,dtype=np.int32);right=left.copy();active=np.ones(elapsed.shape,dtype=bool)
        for index in range(1,count):
            hit=active&(phase>=keys[index-1]['phase'])&(phase<keys[index]['phase'])
            left[hit]=index-1;right[hit]=index;active[hit]=False
        phases=np.array([k['phase'] for k in keys],dtype=np.int32)
        diff=phases[right]-phases[left];delta=i32(phase-phases[left]);valid=diff>0
        coords=[]
        for axis in ('x','y'):
            values=np.array([k[axis] for k in keys],dtype=np.int32)
            result=i32(values[right]*10)
            result[valid]=i32(values[left[valid]]*10+div(i32(i32(values[right[valid]]-values[left[valid]])*10*delta[valid]),diff[valid]))
            coords.append(result)
        return coords
    x,y=track(start)
    if speed>1 and action['flags']&32:
        fx,fy=track(start+count)
        x=i32(i32((5-speed)*x)+i32((speed-1)*fx))>>2
        y=i32(i32((5-speed)*y)+i32((speed-1)*fy))>>2
    return phase,x,y


FIELDS=['elapsedMilliseconds','actionDuration','clipOrdinal','clipId','clipStart','clipEnd',
    'requestedPhase','normalizedPhase','motionPhase','motionX','motionY']


def history(graph,body,action,speed,times):
    total,clips=durations(graph,body,action,speed);times=i32(times)
    assert np.all(times>=0) and np.all(times[1:]>=times[:-1])
    ordinal=0;start=0;end=clips[0]['duration'];selections=[]
    for clock in times:
        if clock>end:
            ordinal+=1;assert ordinal<len(clips),'A graph decision is required.'
            start=end;end+=clips[ordinal]['duration']
        selections.append((ordinal,clips[ordinal]['clipId'],start,end,clips[ordinal]['mode']))
    selections=np.asarray(selections,dtype=np.int32)
    requested=i32(div(i32(i32(times-selections[:,2])<<8),i32(selections[:,3]-selections[:,2]))<<8)
    normalized=np.where(selections[:,4]==0,requested&65535,np.minimum(65535,np.maximum(0,requested)))
    phase,x,y=motion(graph,action,speed,times,total)
    values=np.column_stack([times,np.full(len(times),total,dtype=np.int32),selections[:,:4],requested,normalized,phase,x,y]).astype('<i4')
    return total,clips,values


def main():
    source=json.loads((ROOT/'output/mobile-pg-animation-graph-census.json').read_text())
    corpus=[];bindings=[];totals=collections.Counter();resolved={}
    for variant in source['variants']:
        package=variant['package'];graph=json.loads((ROOT/'output/mobile-pg-animation-graph-reference'/f'{package}.json').read_text())
        body=json.loads((ROOT/'output/mobile-pg-body-reference'/f'{package}.json').read_text())
        dependency=dict(graph=graph,clipOffsets=body['clipOffsets'],clips=body['clips'])
        key=variant['resource']['sha256'];value=canonical(dependency)
        if key in resolved:assert resolved[key]==value,'Equal graph payloads have different resolved clip semantics.'
        else:resolved[key]=value
        bindings.append(dict(package=package,path=variant['path'],resource=variant['resource'],resolvedSha256=sha(value)))
    for payload,entry in source['payloads'].items():
        package=entry['package'];dep=json.loads(resolved[payload]);graph=dep['graph'];body=dep
        records=[]
        for action in graph['actions']:
            if action['kind'] not in (0,1,4,5,6):continue
            for speed in range(1,6):
                total,clips=durations(graph,body,action,speed);end=sum(c['duration'] for c in clips)
                times=np.arange(end+1,dtype=np.int32);_,_,dense=history(graph,body,action,speed,times)
                selected={0,1,end//2,end-1,end};boundary=0
                for c in clips:
                    boundary+=c['duration'];selected.update(t for t in (boundary-1,boundary,boundary+1) if 0<=t<=end)
                selected=sorted(selected);_,_,samples=history(graph,body,action,speed,selected)
                # All originals have at most two clips. This deliberate sparse
                # history proves native single-advance admission independently.
                sparse=[0,end] if len(clips)>1 else [0,end//2,end]
                _,_,sparse_values=history(graph,body,action,speed,sparse)
                records.append(dict(actionIndex=action['index'],speed=speed,actionDuration=total,clips=clips,
                    samples=[dict(zip(FIELDS,map(int,row))) for row in samples],
                    sparseSamples=[dict(zip(FIELDS,map(int,row))) for row in sparse_values],
                    denseSampleCount=len(times),denseSha256=sha(dense.tobytes())))
                totals['actionSpeedCases']+=1;totals['denseStates']+=len(times);totals['selectedStates']+=len(samples)
                totals['cumulativeDurationDiffers']+=total!=end
        # Original node reflection and exact x/y*10 have explicit fixture rows.
        placements=[dict(node=n['index'],action=n['action'],nativeX=n['x']*10,nativeY=n['y']*10,
            mirror=n['mirrorCode']!=0) for n in graph['nodes']]
        totals['nodes']+=len(placements)
        corpus.append(dict(package=package,graphSha256=payload,resolvedSha256=sha(resolved[payload]),
            graph=graph,clipOffsets=body['clipOffsets'],clips=body['clips'],cases=records,placements=placements))
    output=ROOT/'output/mobile-pg-animation-stage';output.mkdir(exist_ok=True)
    target=output/'MobilePgAnimationTimeline.json'
    report=dict(packages=len(bindings),payloads=len(corpus),fields=FIELDS,digestEncoding='little-endian signed int32 rows',
        counts=dict(totals),bindings=bindings,corpus=corpus)
    target.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(dict(packages=len(bindings),payloads=len(corpus),counts=dict(totals),bytes=target.stat().st_size,sha256=sha(target.read_bytes())),indent=2))


if __name__=='__main__':main()

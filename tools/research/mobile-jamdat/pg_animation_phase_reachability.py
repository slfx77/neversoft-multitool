"""Check every native dense action-clock phase against authored key ordering.

This tests denominator reachability without rendering or executing Java. It
keeps the full action/speed clock history and independently searches native keys.
"""
import json
from pathlib import Path
import numpy as np

from pg_animation_graph_reference import ROOT, sha
from pg_animation_timeline_reference import durations, history


def main():
    source=json.loads((ROOT/'output/mobile-pg-animation-graph-census.json').read_text())
    for row in source['variants']: assert sha((ROOT/row['path']).read_bytes())==row['package']
    families=[]
    for digest,payload in source['payloads'].items():
        package=payload['package']; graph=json.loads((ROOT/'output/mobile-pg-animation-graph-reference'/(package+'.json')).read_text())
        body=json.loads((ROOT/'output/mobile-pg-body-reference'/(package+'.json')).read_text())
        clips={c['offset']:c for c in body['clips']}; requested=set(); states=0; action_cases=[]
        for action in graph['actions']:
            if action['kind'] not in (0,1,4,5,6): continue
            for speed in range(1,6):
                total,selected=durations(graph,body,action,speed); end=sum(c['duration'] for c in selected)
                _,_,values=history(graph,body,action,speed,np.arange(end+1,dtype=np.int32))
                assert np.all(values[:,6]&255==0)
                phase_rows=np.unique(values[:,[3,7]],axis=0)
                requested.update(map(tuple,phase_rows.tolist())); states+=len(values)
                action_cases.append(dict(action=action['index'],speed=speed,states=len(values),uniqueClipPhases=len(phase_rows)))
        intervals=[]
        for clip_id,phase in sorted(requested):
            clip=clips[body['clipOffsets'][clip_id]]; keys=clip['keys']; logical=len(keys)+(clip['mode']==0)
            left=0; search=1
            while search<logical-1:
                if phase>=keys[search]['phase']:left=search;search+=1
                else: search=logical*2;break
            wrap=clip['mode']==0 and search==logical-1; right=0 if wrap else left+1
            denominator=(65535 if wrap else keys[right]['phase'])-keys[left]['phase']
            assert denominator!=0,(digest,clip_id,phase,left,right)
            intervals.append(dict(clipId=clip_id,phase=phase,firstKey=left,nextKey=right,wrap=wrap,denominator=denominator))
        assert clips[body['clipOffsets'][24]]['mode']==0
        assert (24,65535) not in requested
        families.append(dict(graphSha256=digest,package=package,states=states,cases=action_cases,
            uniqueClipPhases=len(requested),clip24Phases=sorted(phase for clip,phase in requested if clip==24),intervals=intervals))
    report=dict(packages=len(source['variants']),states=sum(f['states'] for f in families),
        uniqueClipPhases=sum(f['uniqueClipPhases'] for f in families),families=families,
        conclusion='All dense authored action/speed clock phases have a nonzero source-selected denominator; mode-zero clip24 cannot select65535 because its clock has eight zero low bits.')
    assert report['states']==1343234
    (ROOT/'output/mobile-pg-animation-phase-reachability.json').write_text(json.dumps(report,separators=(',',':'))+'\n')
    print(json.dumps({k:v for k,v in report.items() if k!='families'},indent=2))


if __name__=='__main__':main()

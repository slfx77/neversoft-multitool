"""Retain original PG atlas-cache generation and reachable helper identities."""
import collections
import json
from pathlib import Path
import zipfile
from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
from pg_pose_evaluation_audit import locals_normalized,sha,digest


def main():
    inventory=json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text());rows=[];proof={};parsed={}
    for row in inventory['variants']:
        loader=row['loaderCandidates'][0];method=inventory['proof'][loader['normalizedSha256']]['original']
        targets={tuple(op['ref']) for op in method[2] if op['ref'] and '[[[I' in op['ref'][2] and '(' in op['ref'][2]}
        assert len(targets)<=1;helpers=[];dispatch=[]
        with zipfile.ZipFile(row['path']) as jar:
            entries={name for name in jar.namelist() if name.endswith('.class')}
            def source(name):
                raw=jar.read(name);h=sha(raw)
                if h not in parsed:parsed[h]=class_file(raw,include_pool=True)
                methods,pool=parsed[h];return methods,pool,h
            pending=set(targets);seen=set()
            while pending:
                target=pending.pop()
                if target in seen:continue
                seen.add(target);name=target[0]+'.class';methods,pool,h=source(name)
                matches=[method for method in methods if tuple(method[:2])==target[1:]]
                if not matches:
                    implementations=[]
                    for candidate in sorted(entries):
                        cm,cp,ch=source(candidate)
                        implementations.extend((candidate,cp,ch,m) for m in cm if tuple(m[:2])==target[1:])
                    assert len(implementations)==1,(row['package'],target)
                    name,pool,h,implementation=implementations[0];matches=[implementation]
                    dispatch.append(dict(declared=list(target),implementation=[name[:-6],*implementation[:2]],classSha256=h))
                assert len(matches)==1;helper=matches[0]
                normalized,aliases=normalize(helper,pool,name[:-6],'z',{});normalized=locals_normalized(normalized);key=digest(normalized)
                proof.setdefault(key,dict(original=helper,normalized=normalized,aliases=aliases))
                helpers.append(dict(sourceClass=name,classSha256=h,method=helper[:2],instructions=len(helper[2]),normalizedSha256=key))
                pending|={tuple(op['ref']) for op in helper[2] if op['ref'] and op['op'] in (182,183,184,185) and op['ref'][0]+'.class' in entries}
        rows.append(dict(package=row['package'],loader=loader,cacheGenerationCalls=sorted(targets),helpers=sorted(helpers,key=lambda h:(h['sourceClass'],h['method'])),virtualDispatch=dispatch))
    output=dict(packages=len(rows),variants=rows,proof=proof)
    Path('output/mobile-pg-body-cache-audit.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps(dict(packages=len(rows),inlined=sum(not row['cacheGenerationCalls'] for row in rows),
        factored=sum(bool(row['cacheGenerationCalls']) for row in rows),helperBodies=len(proof),
        helperCounts=dict(collections.Counter(len(row['helpers']) for row in rows))),indent=2))


if __name__=='__main__':main()

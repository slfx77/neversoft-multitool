"""Retain all PG body composition/drawing branches and reachable own helpers.

This is static disassembly, never execution of the original program. It excludes
the already retained joint evaluator, but keeps whole component loops and cache
draw routines, their classes, arithmetic, literals and branch targets.
"""
import collections
import json
from pathlib import Path
import zipfile

from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
from pg_pose_evaluation_audit import locals_normalized, sha, digest


def complete_slice(method, code):
    offsets={op['offset'] for op in code}
    targets=sorted({op['branchTarget'] for op in code if op['branchTarget'] is not None and op['branchTarget'] not in offsets})
    sentinels=[dict(op=177,literal=None,ref=None,offset=target,operandHex='',branchTarget=None) for target in targets]
    return (*method[:2],code+sentinels)


def main():
    inventory=json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())
    evaluation={row['package']:row for row in json.loads(Path('output/mobile-pg-pose-evaluation-audit.json').read_text())['variants']}
    rows=[];proof={};parsed={}
    for row in inventory['variants']:
        rider=inventory['proof'][row['rider']['normalizedSha256']]['original']
        code=rider[2]
        calls=[op['ref'] for op in code if op['ref'] and op['ref'][2]=='(Ljavax/microedition/lcdui/Graphics;)V']
        assert len(calls)<=1
        with zipfile.ZipFile(row['path']) as jar:
            entries={name for name in jar.namelist() if name.endswith('.class')}
            def source(name):
                raw=jar.read(name);h=sha(raw)
                if h not in parsed:parsed[h]=class_file(raw,include_pool=True)
                methods,pool=parsed[h]
                return methods,pool,h
            if calls:
                target=calls[0];name=target[0]+'.class';methods,pool,h=source(name)
                method=next(m for m in methods if tuple(m[:2])==tuple(target[1:]))
            else:
                end=evaluation[row['package']]['end']
                first=next(i for i,op in enumerate(code) if op['offset']==end)
                method=complete_slice(rider,[op for op in code[first:] if op['op']!=177])
                name=row['rider']['sourceClass'];_,pool,h=source(name)
            normalized,aliases=normalize(method,pool,name[:-6],'z',{})
            normalized=locals_normalized(normalized);key=digest(normalized)
            proof.setdefault(key,dict(original=method,normalized=normalized,aliases=aliases))
            def own_calls(code):
                return {tuple(op['ref']) for op in code if op['ref'] and op['op'] in (182,183,184,185)
                    and op['ref'][0]+'.class' in entries}
            pending=own_calls(method[2]);seen=set();helpers=[];dispatch=[]
            while pending:
                target=pending.pop()
                if target in seen:continue
                seen.add(target);helper_name=target[0]+'.class';methods,helper_pool,hh=source(helper_name)
                matches=[m for m in methods if tuple(m[:2])==target[1:]]
                if not matches:
                    implementations=[]
                    for candidate in sorted(entries):
                        candidate_methods,candidate_pool,candidate_hash=source(candidate)
                        for candidate_method in candidate_methods:
                            if tuple(candidate_method[:2])==target[1:]:
                                implementations.append((candidate,candidate_pool,candidate_hash,candidate_method))
                    assert len(implementations)==1,(row['package'],target,[(c,m[:2]) for c,p,h,m in implementations])
                    helper_name,helper_pool,hh,implementation=implementations[0]
                    dispatch.append(dict(declared=list(target),implementation=[helper_name[:-6],*implementation[:2]],classSha256=hh))
                    matches=[implementation]
                assert len(matches)==1,(row['package'],target)
                helper=matches[0]
                normalized,aliases=normalize(helper,helper_pool,helper_name[:-6],'z',{})
                normalized=locals_normalized(normalized);hk=digest(normalized)
                proof.setdefault(hk,dict(original=helper,normalized=normalized,aliases=aliases))
                helpers.append(dict(sourceClass=helper_name,classSha256=hh,method=helper[:2],instructions=len(helper[2]),normalizedSha256=hk))
                pending|=own_calls(helper[2])
            direct=[dict(offset=op['offset'],target=op['ref']) for op in method[2]
                if op['ref'] and op['op'] in (182,183,184,185) and op['ref'][0]+'.class' not in entries]
        rows.append(dict(package=row['package'],sourceClass=name,classSha256=h,method=method[:2],
            start=method[2][0]['offset'],instructions=len(method[2]),normalizedSha256=key,directApis=direct,
            helpers=sorted(helpers,key=lambda item:(item['sourceClass'],item['method'])),virtualDispatch=dispatch))
    groups=collections.defaultdict(list)
    for row in rows:groups[row['normalizedSha256']].append(row['package'])
    output=dict(packages=len(rows),groups=dict(groups),variants=rows,proof=proof)
    Path('output/mobile-pg-body-drawing-audit.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps(dict(packages=len(rows),groups=[dict(sha256=h,packages=len(ps),representative=ps[0],
        instructions=next(row['instructions'] for row in rows if row['package']==ps[0])) for h,ps in groups.items()]),indent=2))


if __name__=='__main__':main()

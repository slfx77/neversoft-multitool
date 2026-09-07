"""All-76 PG action duration, selected phase and graph control source evidence.

No game execution. Full native methods and member bindings are retained; equal
normalized hashes do not erase unaudited gameplay branches or caller state.
"""
import collections
import json
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
from pg_animation_graph_reference import sha, canonical


def same(a, b): return a and b and tuple(a[1:]) == tuple(b[1:])


def main():
    graph = json.loads((ROOT / 'output/mobile-pg-animation-graph-census.json').read_text())['variants']
    bodies = {r['package']:r for r in json.loads((ROOT / 'output/mobile-pg-body-source-inventory.json').read_text())['variants']}
    profiles = {r['package']:r for r in json.loads((ROOT / 'output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    variants, proofs, shapes = [], {}, collections.defaultdict(collections.Counter)
    for row in graph:
        package = row['package']; all_methods = []
        with zipfile.ZipFile(ROOT / row['path']) as jar:
            for source in profiles[package]['sourceClasses']:
                raw = jar.read(source['entry']); assert sha(raw) == source['sha256']
                methods, pool = class_file(raw, include_pool=True)
                all_methods.extend((source, method, pool) for method in methods)
        candidates = []
        for source, method, pool in all_methods:
            if method[1] not in ('(II)V', '(I)I'): continue
            literals = [o['literal'] for o in method[2]]
            if all(v in literals for v in (50, 10, 16)) and (6 in literals or 64 in literals):
                candidates.append((source, method, pool))
        controllers = [m for m in candidates if m[1][1] == '(II)V']
        aggregate = [m for m in candidates if m[1][1] == '(I)I']
        assert len(controllers) == len(aggregate) == 1, (package, [(m[0]['entry'],m[1][:2]) for m in candidates])
        controller = controllers[0]; writes = [o['ref'] for o in controller[1][2] if o['op'] == 181]
        assert len(writes) == 3 and all(r[2] == 'I' for r in writes)
        clip, start, end = writes
        rider = bodies[package]['rider']
        draw = next(m for m in all_methods if m[0]['entry'] == rider['sourceClass'] and list(m[1][:2]) == rider['method'])
        phases = []
        for at,op in enumerate(draw[1][2]):
            if not rider['start'] <= op['offset'] < rider['end']: continue
            code = draw[1][2][at:at+15]
            if len(code) != 15: continue
            expected = [None,180,None,180,100,None,120,None,180,None,180,100,108,None,120]
            if all(e is None or o['op'] == e for e,o in zip(expected,code)) and code[5]['literal'] == code[13]['literal'] == 8:
                if same(code[3]['ref'],start) and same(code[8]['ref'],end) and same(code[10]['ref'],start): phases.append(code)
        assert len(phases) == 1, (package,len(phases))
        phase = phases[0]; clock = phase[1]['ref']
        advances = [m for m in all_methods if m[1][1] == '()Z'
            and any(same(o['ref'],clock) for o in m[1][2]) and any(same(o['ref'],end) for o in m[1][2])]
        assert len(advances) == 1, (package,[(m[0]['entry'],m[1][:2]) for m in advances])
        advance = advances[0]
        selected = dict(clipController=controller, actionDuration=aggregate[0], graphAdvance=advance)
        # The source calls set up the node, action session, clip and route.
        agg_target = [aggregate[0][0]['entry'][:-6], *aggregate[0][1][:2]]
        action = [m for m in all_methods if m[1][1] == '(II)V'
            and any(same(o['ref'],agg_target) for o in m[1][2])]
        assert len(action) == 1; selected['actionController'] = action[0]
        node = [m for m in all_methods if m[1][1] == '(I)V' and len(m[1][2]) < 120
            and sum(o['literal'] == 10 for o in m[1][2]) == 2
            and any(o['literal'] == -5 for o in m[1][2])]
        assert len(node) == 1, (package,[(m[0]['entry'],m[1][:2]) for m in node]); selected['nodeController'] = node[0]
        updater = [m for m in all_methods if m[1][1] == '(JI)V' and any(same(o['ref'],clock) for o in m[1][2])]
        assert len(updater) == 1; selected['clockUpdater'] = updater[0]
        controls = {}
        for role,(source,method,pool) in selected.items():
            body,aliases = normalize(method,pool,source['entry'][:-6],row['source']['resource']['target'][0],{})
            digest = sha(canonical(body)); shapes[role][digest] += 1
            proofs.setdefault(digest,dict(original=method,normalized=body,aliases=aliases))
            controls[role] = dict(sourceClass=source['entry'],sourceSha256=source['sha256'],method=method[:2],
                instructions=len(method[2]),normalizedSha256=digest,memberAliases=aliases)
        clock_writes = [dict(sourceClass=source['entry'],sourceSha256=source['sha256'],method=method[:2],
            offset=o['offset'],instructions=method[2][max(0,i-22):i+1])
            for source,method,pool in all_methods for i,o in enumerate(method[2]) if o['op']==181 and same(o['ref'],clock)]
        # Keep the exact strict comparison at the advance entry: clock <= end
        # branches over advancement, so the admitted condition is clock > end.
        comparisons = [advance[1][2][i:i+5] for i,o in enumerate(advance[1][2]) if same(o['ref'],clock)
            and i+4<len(advance[1][2]) and same(advance[1][2][i+2]['ref'],end)
            and advance[1][2][i+3]['op']==164]
        assert len(comparisons)==1,(package,comparisons)
        variants.append(dict(package=package,path=row['path'],roles=dict(clip=clip,start=start,end=end,clock=clock,
                playerX=[o['ref'] for o in node[0][1][2] if o['op']==181][-2],
                playerY=[o['ref'] for o in node[0][1][2] if o['op']==181][-1]),
            phase=dict(sourceClass=draw[0]['entry'],sourceSha256=draw[0]['sha256'],method=draw[1][:2],instructions=phase),
            strictAdvanceProof=comparisons[0],methods=controls,clockWrites=clock_writes))
    result=dict(packages=len(variants),normalizedShapes={k:dict(v) for k,v in shapes.items()},variants=variants,proof=proofs)
    target=ROOT/'output/mobile-pg-animation-source-audit.json'; target.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(dict(packages=len(variants),shapes={k:len(v) for k,v in shapes.items()},
        clockWrites=sum(len(r['clockWrites']) for r in variants),outputBytes=target.stat().st_size),indent=2))


if __name__ == '__main__': main()

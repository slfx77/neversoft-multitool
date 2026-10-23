"""Exact PG source identities, native canvas metrics and cache-family bindings.

These are bounded research bindings, not an assertion that every whole scene
renderer has passed independent pixel comparison. All original class identities
are retained so inherited implementations cannot escape a loader-only gate.
"""
import collections
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file, Cursor
from pg_scene_source_audit import normalize
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def digest(raw):return hashlib.sha256(raw).hexdigest()
def aload(op):return op['op']==25 or 42<=op['op']<=45
def iload(op):return op['op']==21 or 26<=op['op']<=29
def istore(op):return op['op']==54 or 59<=op['op']<=62


def header(raw):
    c=Cursor(raw);assert c.u4()==0xcafebabe;c.take(4);pool=[None]*c.u2();i=1
    while i<len(pool):
        tag=c.u1()
        if tag==1:value=c.take(c.u2()).decode('utf8',errors='replace')
        elif tag in(3,4):value=c.u4()
        elif tag in(5,6):value=c.take(8)
        elif tag in(7,8,16):value=c.u2()
        elif tag in(9,10,11,12,18):value=(c.u2(),c.u2())
        elif tag==15:value=(c.u1(),c.u2())
        else:raise ValueError(tag)
        pool[i]=(tag,value);i+=2 if tag in(5,6) else 1
    flags,this,parent=c.u2(),c.u2(),c.u2()
    name=lambda index:pool[pool[index][1]][1] if index else None
    return dict(name=name(this),parent=name(parent),abstract=bool(flags&0x400))


def metrics(code,color):
    start=next(i for i,op in enumerate(code) if op['ref']==color)
    fills=[i for i,op in enumerate(code) if i>start and op['ref']==['javax/microedition/lcdui/Graphics','fillRect','(IIII)V']]
    first,second=fills[:2];a,b=code[first-8:first],code[second-7:second]
    backdrop=None
    if a[-1]['op']==100:
        assert iload(a[4]) and aload(a[5]) and a[6]['op']==180 and a[6]['ref'][2]=='I'
        backdrop=a[6]['ref']
    else:a=code[first-5:first]
    assert aload(a[0]) and [op['literal'] for op in a[1:3]]==[0,0] and a[3]['literal'] is not None and iload(a[4])
    assert aload(b[0]) and b[1]['literal']==0 and iload(b[2]) and b[3]['literal']==a[3]['literal']
    assert b[4]['literal'] is not None and b[5]==dict(a[4],offset=b[5]['offset']) and b[6]['op']==100
    width,height=a[3]['literal'],b[4]['literal'];patterns=[]
    for i in range(max(0,start-80),start-21):
        s=code[i:i+22]
        if s[0]['literal']!=height//2:continue
        if not(aload(s[1]) and s[2]['op']==180 and s[2]['ref'][2]=='[S' and s[3]['literal']==1 and s[4]['op']==53):continue
        assert s[5]['op']==154 and s[5]['branchTarget']==s[8]['offset'] and s[6]['literal']==0
        assert s[7]['op']==167 and s[7]['branchTarget']==s[21]['offset']
        assert aload(s[8]) and s[9]['op']==180 and s[9]['ref'][2]=='I' and s[10]['literal']==8 and s[11]['op']==120
        assert s[12]['literal'] in (4363,6400,8727,12000,20000)
        assert aload(s[13]) and s[14]['ref']==s[2]['ref'] and s[15]['literal']==1
        assert [op['op'] for op in s[16:22]]==[53,104,16,122,108,100] and s[18]['literal']==8
        patterns.append(s)
    assert len(patterns)==1,(width,height,len(patterns))
    s=patterns[0]
    return dict(width=width,height=height,centerX=width//2,centerY=height//2,projection=s[12]['literal'],
                scalesField=s[2]['ref'],cameraYField=s[9]['ref'],backdropHeightField=backdrop,
                firstFillOffset=code[first]['offset'],secondFillOffset=code[second]['offset'],horizonProof=s)


def main():
    census=json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']
    canvas=json.loads(pathlib.Path('output/mobile-pg-scene-canvas-inventory.json').read_text())
    canvases={r['package']:r for r in canvas['variants']}
    loaders={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-source-audit.json').read_text())['variants']}
    # Manually inspected selected-loader representatives: cached branch either
    # calls the six-int cache builder or contains its Image[14][][] body inline.
    cached_prefixes={'10adc64bc33d','15ad4b46c8bb','194c94869e53','20ecbf6922fc','37627a79d81a',
        '40d30a5a52ec','4454f88dd540','5d860c0bc476','7a90c4a5d373','a160adb770b9',
        'bde808d57c80','cbddc440cf67','da886998b385','f236c953f340'}
    shapes={};rows=[];proof={};parsed={}
    for row in census:
        package=row['package'];audit=loaders[package];classes={}
        with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', row['outputPath']))) as jar:
            for name in jar.namelist():
                if not name.endswith('.class'):continue
                raw=jar.read(name);sha=digest(raw)
                if sha not in parsed:parsed[sha]=(*class_file(raw,include_pool=True),header(raw))
                classes[name[:-6]]=(sha,*parsed[sha])
        shape=audit['normalizedSha256'];representative=shapes.setdefault(shape,package[:12])
        mode='cached-indexed-triangles' if representative in cached_prefixes else 'direct-triangles'
        c=canvases[package];assert len(c['candidates'])==1
        renderer=c['candidates'][0];code=canvas['proof'][renderer['methodSha256']][2]
        try:native=metrics(code,c['destination'])
        except AssertionError as error:raise AssertionError(package) from error
        owner=audit['sourceClass'][:-6];loader=next(m for m in classes[owner][1] if list(m[:2])==audit['loader'])
        resource_owner=audit['resourceCalls']['matrix']['target'][0]
        helpers=[]
        def descendants(base):
            found=[]
            for name,info in classes.items():
                p=name
                while p in classes:
                    if p==base:found.append(name);break
                    p=classes[p][3]['parent']
            return found
        # Include image/triangle callees of the selected loader and renderer;
        # recursively retain their own relevant helpers (not just direct calls).
        helper_queue=[loader,canvas['proof'][renderer['methodSha256']]];visited=set()
        while helper_queue:
          caller=helper_queue.pop(0)
          caller_key=digest(json.dumps(caller,separators=(',',':')).encode())
          if caller_key in visited:continue
          visited.add(caller_key)
          for op in caller[2]:
            if op['op'] not in(182,183,184,185) or not op['ref'] or op['ref'][0] not in classes:continue
            target=op['ref'];options=[]
            for name in descendants(target[0]) if op['op']==182 else [target[0]]:
                for method in classes[name][1]:
                    if method[:2]==tuple(target[1:]):options.append((name,method))
            # Retain relevant image allocation/lookup/release, image decoder,
            # shape cache and cleanup helpers. Progress/gameplay methods remain
            # protected by full original class identities, without fake semantics.
            if target[2] not in('(III)V','(IIII)V','(IIIII)V','(IIIIII)V','(IIIIIII)V','(III)I','(II)V','([BI)V',
                '(Ljavax/microedition/lcdui/Graphics;IIIII)V','(III[B[BZ)[B','()V'):continue
            for name,method in options:
                normalized,_=normalize(method,classes[name][2],name,resource_owner,{})
                hashed=digest(json.dumps(normalized,separators=(',',':')).encode());proof.setdefault(hashed,normalized)
                helpers.append(dict(caller=caller[:2],callOffset=op['offset'],target=target,implementationClass=name+'.class',
                    implementationClassSha256=classes[name][0],method=method[:2],normalizedSha256=hashed,
                    instructions=len(method[2])))
                if target[2]!='()V':helper_queue.append(method)
        visibility_id=row['imageBankCalls'][1]['resourceId']+1
        visibility_calls=[]
        for name,info in classes.items():
          for method in info[1]:
            for i,op in enumerate(method[2][1:-1],1):
              if op['op']!=184 or not op['ref'] or op['ref'][0]!=resource_owner or op['ref'][2]!='(I)[B':continue
              if method[2][i-1]['literal']!=visibility_id:continue
              following=method[2][i+1];assert following['op']==181
              field=following['ref'];selected_visibility=any(item['op']==180 and item['ref']==field for item in loader[2])
              if not selected_visibility:
                stores=[loader[2][i-3:i+1] for i,item in enumerate(loader[2]) if item['op']==84 and loader[2][i-1]['literal']==1]
                assert len(stores)==1 and aload(stores[0][0]) and iload(stores[0][1]) and stores[0][2]['literal']==1,(package,stores)
              assert any(item['op']==180 and item['ref']==list(field) for item in code),(package,field)
              visibility_calls.append(dict(sourceClass=name+'.class',sourceSha256=info[0],method=method[:2],
                  offset=op['offset'],resourceId=visibility_id,target=op['ref'],destination=field,
                  imageLoadPolicy='visible-placement-mask' if selected_visibility else 'all-logical-images'))
        assert len(visibility_calls)==1,(package,visibility_id,visibility_calls)
        binding=dict(package=package,matrixResource=row['matrixResource'],imageBanksResource=row['imageBankCalls'][0]['resourceId'],
            imageOffsetsResource=row['imageBankCalls'][1]['resourceId'],visibilityResource=visibility_id,
            visibilitySource=visibility_calls[0],
            imageLoadPolicy=visibility_calls[0]['imageLoadPolicy'],
            canvas=native,selectedAreaLoader=dict(sourceClass=audit['sourceClass'],sourceSha256=audit['sourceSha256'],
                method=audit['loader'],normalizedSha256=shape),sceneRenderer=renderer,
            pointChainMode=mode,pointChainCacheScaleIndex=8 if mode.startswith('cached') else None,
            unusedImageCachePolicy='release-unrequested' if any(op['ref'] and op['ref'][2]=='(II)V' and op['op'] in(182,183) for op in loader[2]) else 'retain-unrequested',
            helpers=helpers,requiredOriginalClasses=[dict(entry=name+'.class',sha256=info[0],parent=info[3]['parent'],abstract=info[3]['abstract'])
                for name,info in sorted(classes.items())],collectibleOverrides=row['collectibleOverrides'])
        rows.append(binding)
    report=dict(packages=len(rows),loaderShapes=len(shapes),canvasCounts=dict(collections.Counter(f"{r['canvas']['width']}x{r['canvas']['height']}" for r in rows)),
        pointChainModes=dict(collections.Counter(r['pointChainMode'] for r in rows)),variants=rows,helperProof=proof,
        limitation='Source-gated research bindings; complete per-revision scene raster equivalence is a separate check.')
    pathlib.Path('output/mobile-pg-scene-profile-bindings.json').write_text(json.dumps(report,indent=2))
    print(json.dumps({k:v for k,v in report.items() if k not in('variants','helperProof')},indent=2))


if __name__=='__main__':main()

"""Retain complete PG joint evaluator slices and every reachable math helper.

Frame/angle source proof is inherited from pg_body_source_inventory. This keeps
all branch targets and arithmetic; normalized groups are reviewed as templates.
"""
import collections
import hashlib
import json
from pathlib import Path
import zipfile

from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize


def sha(raw): return hashlib.sha256(raw).hexdigest()
def digest(value): return sha(json.dumps(value,separators=(',',':')).encode())


def locals_normalized(code):
    """Rename only JVM local identities, including wide signed iinc operands.

    All branch targets, increment values and arithmetic operations survive.
    Wide iinc is an encoding choice for the same signed local increment.
    """
    slots={};result=[]
    def slot(number):
        if number not in slots:slots[number]=len(slots)
        return slots[number]
    for op,literal,ref,operand in code:
        if op in (21,25):slot(int(operand,16))
        elif isinstance(op,int) and (26<=op<=29 or 42<=op<=45):slot(op-(26 if op<=29 else 42))
        elif op==196:
            wide=bytes.fromhex(operand)
            assert wide[0]==132 and len(wide)==5,('Unreviewed wide opcode',wide.hex())
    for op,literal,ref,operand in code:
        if op in (21,25,54,58):
            op,operand={21:'ILOAD',25:'ALOAD',54:'ISTORE',58:'ASTORE'}[op],slot(int(operand,16))
        elif isinstance(op,int) and (26<=op<=29 or 42<=op<=45 or 59<=op<=62 or 75<=op<=78):
            base=next(base for base in (26,42,59,75) if base<=op<=base+3)
            op,operand={26:'ILOAD',42:'ALOAD',59:'ISTORE',75:'ASTORE'}[base],slot(op-base)
        elif op==132:
            pair=bytes.fromhex(operand)
            op,operand='IINC',[slot(pair[0]),int.from_bytes(pair[1:],'big',signed=True)]
        elif op==196:
            wide=bytes.fromhex(operand)
            op,operand='IINC',[slot(int.from_bytes(wide[1:3],'big')),int.from_bytes(wide[3:],'big',signed=True)]
        result.append([op,literal,ref,operand])
    return result


def main():
    inventory=json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())
    rows=[];proof={};parsed={}
    for row in inventory['variants']:
        source=row['evaluator'];method=inventory['proof'][source['normalizedSha256']]['original'];code=method[2]
        first=next(i for i,op in enumerate(code) if op['op']==181 and op['ref'][2]=='Z')+1
        last=max(i for i,op in enumerate(code) if op['op']==79)
        assert [op['op'] for op in code[last+1:last+3]]==[132,167]
        end=last+3
        sliced=(*method[:2],code[first:end]+[dict(op=177,literal=None,ref=None,offset=code[end]['offset'],operandHex='',branchTarget=None)])
        helpers=[]
        with zipfile.ZipFile(row['path']) as jar:
            raw=jar.read(source['sourceClass']);class_hash=sha(raw)
            if class_hash not in parsed:parsed[class_hash]=class_file(raw,include_pool=True)
            _,pool=parsed[class_hash]
            body,aliases=normalize(sliced,pool,source['sourceClass'][:-6],'z',{})
            normalized=locals_normalized(body);key=digest(normalized)
            proof.setdefault(key,dict(original=sliced,normalized=normalized,aliases=aliases))
            pending={tuple(op['ref']) for op in sliced[2] if op['ref'] and op['ref'][2] in ('(I)I','(II)I')}
            seen=set()
            while pending:
                target=pending.pop()
                if target in seen:continue
                seen.add(target);name=target[0]+'.class';assert name in jar.namelist()
                raw=jar.read(name);h=sha(raw)
                if h not in parsed:parsed[h]=class_file(raw,include_pool=True)
                methods,pool=parsed[h];helper=next(m for m in methods if tuple(m[:2])==target[1:])
                normalized,aliases=normalize(helper,pool,target[0],'z',{});helper_key=digest(normalized)
                proof.setdefault(helper_key,dict(original=helper,normalized=normalized,aliases=aliases))
                helpers.append(dict(sourceClass=name,classSha256=h,method=helper[:2],normalizedSha256=helper_key,instructions=len(helper[2])))
                pending|={tuple(op['ref']) for op in helper[2] if op['ref'] and op['ref'][2] in ('(I)I','(II)I')}
        rows.append(dict(package=row['package'],sourceClass=source['sourceClass'],classSha256=class_hash,
            method=method[:2],start=code[first]['offset'],end=code[end]['offset'],instructions=end-first,
            angleBits=source['angleBits'],frameBytes=source['frameBytes'],normalizedSha256=key,helpers=sorted(helpers,key=lambda h:(h['sourceClass'],h['method']))))
    groups=collections.defaultdict(list)
    for row in rows:groups[row['normalizedSha256']].append(row['package'])
    output=dict(packages=len(rows),groups=dict(groups),variants=rows,proof=proof)
    Path('output/mobile-pg-pose-evaluation-audit.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps(dict(packages=len(rows),groups=[dict(sha256=h,packages=len(ps),representative=ps[0],
        instructions=next(row['instructions'] for row in rows if row['package']==ps[0])) for h,ps in groups.items()]),indent=2))


if __name__=='__main__':main()

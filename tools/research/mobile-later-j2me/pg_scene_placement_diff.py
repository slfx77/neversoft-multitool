"""Readable exact-placement branch diffs; numeric operands remain intact."""
import difflib
import json
import pathlib


def local_names(code, preserve_targets=False):
    slots={};result=[]
    def slot(number):
        if number not in slots:slots[number]=len(slots)
        return slots[number]
    for op,literal,ref,operand in code:
        if op in (21,25):slot(int(operand,16))
        elif isinstance(op,int) and (26<=op<=29 or 42<=op<=45):slot(op-(26 if op<=29 else 42))
    targets=sorted({operand[1] for op,literal,ref,operand in code if isinstance(operand,list) and operand[0]=='instruction'})
    for raw in code:
        op,literal,ref,operand=raw
        if isinstance(op,int) and op in (21,25,54,58):
            op,operand={21:'ILOAD',25:'ALOAD',54:'ISTORE',58:'ASTORE'}[op],slot(int(operand,16))
        elif isinstance(op,int) and (26<=op<=29 or 42<=op<=45 or 59<=op<=62 or 75<=op<=78):
            base=next(base for base in (26,42,59,75) if base<=op<=base+3)
            op,operand={26:'ILOAD',42:'ALOAD',59:'ISTORE',75:'ASTORE'}[base],slot(op-base)
        elif op==132:
            pair=bytes.fromhex(operand);operand=[slot(pair[0]),pair[1]]
        elif not preserve_targets and isinstance(operand,list) and operand[0]=='instruction':operand=['label',targets.index(operand[1])]
        result.append([op,literal,ref,operand])
    return result


def main():
    report=json.loads(pathlib.Path('output/mobile-pg-scene-loop-audit.json').read_text())
    rows=report['variants'];proof=report['proof'];destination=pathlib.Path('output/mobile-pg-scene-placement-diffs');destination.mkdir(exist_ok=True)
    for baseprefix,descriptor in [('1768','(Ljavax/microedition/lcdui/Graphics;IIII)V'),('06fc','(Ljavax/microedition/lcdui/Graphics;I)V')]:
        base=next(r for r in rows if r['package'].startswith(baseprefix))
        lines=lambda r:[json.dumps(v,separators=(',',':'))+'\n' for v in local_names(proof[r['placementSha256']]['normalized'])]
        original=lines(base);seen=set()
        for row in rows:
            if row['method'][1]!=descriptor or row['placementSha256'] in seen:continue
            seen.add(row['placementSha256']);current=lines(row)
            diff=list(difflib.unified_diff(original,current,fromfile=base['package'][:12],tofile=row['package'][:12],n=3))
            (destination/(row['package'][:12]+'.diff')).write_text(''.join(diff))
    print(destination)


if __name__=='__main__':main()

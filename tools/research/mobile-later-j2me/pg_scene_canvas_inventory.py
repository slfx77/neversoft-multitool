"""Resolve PG backdrop-color consumers and retain candidate renderer bytecode."""
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    census=json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']
    parsed={};rows=[];proof={}
    for row in census:
        classes={}
        with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', row['outputPath']))) as jar:
            for name in jar.namelist():
                if not name.endswith('.class'):continue
                raw=jar.read(name);sha=hashlib.sha256(raw).hexdigest()
                if sha not in parsed:parsed[sha]=class_file(raw)
                classes[name]=(sha,parsed[sha])
        calls=[item for item in row['sourceCalls'] if item['resourceId']==row['matrixResource']+3]
        assert len(calls)==1;call=calls[0]
        loader=next(method for method in classes[call['sourceClass']][1] if method[:2]==(call['method'],call['descriptor']))
        index=next(i for i,op in enumerate(loader[2]) if op['offset']==call['offset'])
        assert loader[2][index+1]['op']==181
        destination=loader[2][index+1]['ref'];candidates=[]
        for name,(sha,methods) in classes.items():
            for method in methods:
                if not any(op['ref']==destination and op['op']==180 for op in method[2]):continue
                fills=[i for i,op in enumerate(method[2]) if op['ref']==('javax/microedition/lcdui/Graphics','fillRect','(IIII)V')]
                if len(fills)<2:continue
                digest=hashlib.sha256(json.dumps(method,separators=(',',':')).encode()).hexdigest();proof[digest]=method
                candidates.append(dict(sourceClass=name,classSha256=sha,method=method[:2],methodSha256=digest,
                    instructions=len(method[2]),fills=len(fills),firstFillPrelude=method[2][max(0,fills[0]-30):fills[0]+1],
                    secondFillPrelude=method[2][max(0,fills[1]-20):fills[1]+1],
                    triangleCalls=sum(op['ref']==('javax/microedition/lcdui/Graphics','fillTriangle','(IIIIII)V') for op in method[2])))
        assert candidates,(row['package'],destination)
        rows.append(dict(package=row['package'],colorResource=row['matrixResource']+3,destination=destination,candidates=candidates))
        print(row['package'][:12],[(c['sourceClass'],c['method'],c['fills'],c['triangleCalls']) for c in candidates],flush=True)
    pathlib.Path('output/mobile-pg-scene-canvas-inventory.json').write_text(json.dumps(dict(variants=rows,proof=proof),indent=2))


if __name__=='__main__':main()

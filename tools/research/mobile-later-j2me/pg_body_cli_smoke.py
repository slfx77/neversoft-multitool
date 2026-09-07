"""Actual pg-body CLI validation against independent all-76 typed/pixel references."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import subprocess
import zipfile

from PIL import Image


def sha(raw): return hashlib.sha256(raw).hexdigest()
def canonical(value): return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--output', type=Path, default=Path('output/mobile-pg-body-cli-smoke'))
    parser.add_argument('--package-prefix', action='append', default=[])
    args = parser.parse_args()
    assert args.dll.is_file()
    source = json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())['variants']
    summaries = []; totals = collections.Counter()
    args.output.mkdir(parents=True, exist_ok=True)
    for row in source:
        if args.package_prefix and not any(row['package'].startswith(prefix) for prefix in args.package_prefix): continue
        original = Path(row['path']); assert sha(original.read_bytes()) == row['package']
        before = {str(path): sha(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        reference = json.loads(Path('output/mobile-pg-body-reference', row['package']+'.json').read_text())
        destination = args.output / row['package'][:12]
        result = subprocess.run(['dotnet', str(args.dll), 'pg-body', str(original), '-o', str(destination)],
            capture_output=True, text=True, timeout=120)
        (args.output/(row['package'][:12]+'.log')).write_text(result.stdout+'\n'+result.stderr)
        assert result.returncode == 0, (row['package'], result.stdout, result.stderr)
        manifest = json.loads((destination/'body.json').read_text(encoding='utf-8-sig'))
        assert manifest['schemaVersion'] == 1 and manifest['sourceSha256'] == row['package']
        assert canonical(manifest['data']) == canonical(reference), row['package']+' complete typed mismatch'
        expected = {'body.json'}; image_count = 0; pixels = 0
        with zipfile.ZipFile(original) as jar:
            for resource in reference['resources']:
                name = f"resources/resource_{resource['resourceId']:03d}.bin"; expected.add(name)
                raw = (destination/name).read_bytes(); source_bytes = jar.read(resource['archive'])
                assert raw == source_bytes[resource['archiveOffset']:resource['archiveOffset']+resource['length']]
                assert sha(raw) == resource['sha256']
        for atlas in reference['atlases']:
            directory = f"images/part_{atlas['part']:02d}/variant_{atlas['variant']:02d}"
            images = [('atlas.png',atlas)] if atlas['encodedLength'] else []
            images += [(f"cell_{cell['index']:02d}.png",cell) for cell in atlas['cells']]
            for filename, record in images:
                name = directory+'/'+filename; expected.add(name)
                with Image.open(destination/name) as encoded:
                    decoded=encoded.convert('RGBA');assert decoded.size == (record['width'],record['height'])
                    assert sha(decoded.tobytes()) == record['rgbaSha256'], (row['package'],name)
                image_count+=1;pixels+=record['width']*record['height']
        actual={path.relative_to(destination).as_posix() for path in destination.rglob('*') if path.is_file()}
        assert actual == expected, (row['package'],actual-expected,expected-actual)
        after = {str(path): sha(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        assert before == after, row['package']+' adjacent original changed'
        summary=dict(package=row['package'],files=len(actual),images=image_count,pixels=pixels,
            poses=len(reference['poses']),clips=len(reference['clips']),keys=sum(len(clip['keys']) for clip in reference['clips']),
            typedSha256=sha(canonical(reference)),sourceFilesPreserved=len(before))
        summaries.append(summary);totals.update({key:value for key,value in summary.items() if isinstance(value,int)})
        print(row['package'][:12],image_count,'PNGs',pixels,'pixels',flush=True)
    output=dict(packages=len(summaries),totals=dict(totals),variants=summaries)
    (args.output/'verification.json').write_text(json.dumps(output,indent=2)+'\n')
    print(json.dumps(dict(packages=len(summaries),totals=dict(totals)),indent=2))


if __name__=='__main__': main()

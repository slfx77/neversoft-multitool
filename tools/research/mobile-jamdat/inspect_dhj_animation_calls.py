"""Static original-JAR DHJ animation clocks, call sites and media applicability.

Uses bounded class-file decoding; never instantiates a Java/game class. Records
instruction evidence rather than trusting CFR's duplicated-field rendering.
"""
import collections
import hashlib
import importlib.util
import json
from pathlib import Path
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location('class_audit', ROOT/'tools/research/mobile-later-j2me/p8_canvas_audit.py')
classes = importlib.util.module_from_spec(spec); spec.loader.exec_module(classes)
spec = importlib.util.spec_from_file_location('resource_audit', ROOT/'tools/research/mobile-later-j2me/resource_census.py')
resources = importlib.util.module_from_spec(spec); spec.loader.exec_module(resources)


def sha(data): return hashlib.sha256(data).hexdigest()


def main():
    builds = ROOT/'Sample/Builds'
    catalog = json.loads((builds/'mobile-catalog.json').read_text())
    variants = [v for v in catalog['variants'] if (v.get('title') or {}).get('id') == 'thdj-j2me' and v['status'] == 'imported']
    models = json.loads((ROOT/'output/mobile-mascot-capsule.json').read_text())['resources']
    tracks = json.loads((ROOT/'output/mobile-dhj-tracks.json').read_text())['resources']
    report = []; source_profiles = collections.defaultdict(list)
    for variant in variants:
        package = variant['sha256']; path = package_in(builds / variant['outputPath'])
        assert sha(path.read_bytes()) == package
        inventory = []; callsites = []; media = []; periods = []; strings = []; profiles = {}
        with zipfile.ZipFile(path) as jar:
            assert jar.testzip() is None
            for name in jar.namelist():
                if name.endswith('/'): continue
                raw = jar.read(name); suffix = Path(name).suffix.lower(); digest = sha(raw)
                row = dict(member=name, bytes=len(raw), sha256=digest)
                if suffix == '.class':
                    methods, pool = classes.class_file(raw, True)
                    row['schema'] = 'bounded Java class-file attributes and bytecode'
                    for item in pool:
                        if item and item[0] == 1:
                            text = item[1]
                            if any(term in text.lower() for term in ('video', 'mpeg', '3gpp', 'rtsp', 'capture:', 'audio/', 'mediacontrol', 'createplayer')):
                                strings.append(dict(member=name, value=text))
                    for method, descriptor, instructions in methods:
                        if name in ('ct.class','x.class','af.class','bf.class','al.class','az.class','i.class','ao.class','ac.class'):
                            profiles[name] = digest
                        for i, ins in enumerate(instructions):
                            ref = ins['ref']
                            if ref == ('x','a','B') and ins['op'] == 181:
                                periods.append(dict(member=name, method=method, descriptor=descriptor,
                                                    offset=ins['offset'], value=instructions[i-1]['literal']))
                            if ref and ref[0].startswith('javax/microedition/media'):
                                media.append(dict(member=name, method=method, descriptor=descriptor,
                                                  offset=ins['offset'], reference=ref,
                                                  preceding=instructions[max(0,i-4):i]))
                            relevant = ref and ((ref[0] in ('x','an','ct') and ref[1] == 'a' and ref[2] in ('(J)V','(II)V','(B)V'))
                                or ref == ('z','a','J') or ref == ('i','a','(J)V'))
                            if relevant:
                                prior = [dict(p) for p in instructions[max(0,i-6):i]]
                                for p in prior:
                                    if p['op'] == 20:
                                        constant = pool[int(p['operandHex'],16)]
                                        if constant[0] == 5: p['longLiteral'] = int.from_bytes(constant[1], 'big', signed=True)
                                callsites.append(dict(member=name, method=method, descriptor=descriptor,
                                                      offset=ins['offset'], reference=ref, op=ins['op'], preceding=prior))
                elif suffix in ('.mbac','.mtra'):
                    assert digest in models and len(raw) == models[digest]['size']
                    row.update(schema=models[digest]['data']['kind'], completeTypedSha256=models[digest]['typedSha256'],
                               opaqueTailBytes=20)
                elif suffix == '.track':
                    assert digest in tracks and len(raw) == tracks[digest]['size']
                    row['schema'] = 'complete typed track through exact EOF'
                elif suffix == '.lang':
                    count = resources.inspect_strings(raw, True)
                    assert count == 122
                    row.update(schema='122 length-prefixed modified-UTF8 strings through exact EOF', records=count)
                elif name == '.timestamp':
                    row.update(schema='build timestamp text', text=raw.decode('ascii'))
                elif name.upper() == 'META-INF/MANIFEST.MF':
                    row['schema'] = 'JAR manifest text'; raw.decode('utf-8')
                elif suffix == '.mp3':
                    assert digest == 'f11a14fbca75bf27c1b15de4979d87870920c4209805efaf9448deb21de1b347'
                    assert len(raw) == 241667 and raw[237693:] == bytes(3974)
                    assert all(raw[at:at+4] == bytes.fromhex('fff34864') for at in range(93,237693,144))
                    row.update(schema='verified MPEG audio carrier', leadingFragmentBytes=93,
                               completeFrameOffset=93, completeFrameEnd=237693, completeFrames=1650,
                               trailingZeroBytes=3974, verification='mobile-audio.md exact PCM validation')
                elif suffix in ('.png','.bmp','.mid','.amr'):
                    row.update(schema=resources.identify(raw), verification='existing complete image/audio corpus verification')
                else: raise ValueError('Unaccounted original resource: '+name)
                inventory.append(row)
        assert len(periods) == 2 and all(p['member'] == 'x.class' and p['method'] == '<init>' and p['value'] == 32 for p in periods)
        assert not any(any(t in s['value'].lower() for t in ('videocontrol','video/','capture:','rtsp:')) for s in strings)
        profile_hash = sha(json.dumps(profiles, sort_keys=True, separators=(',',':')).encode())
        source_profiles[profile_hash].append(package)
        report.append(dict(package=package, inventory=inventory, classProfiles=profiles, periodWrites=periods,
                           animationCallsites=callsites, mediaCallsites=media, mediaStrings=strings))
    assert len(report) == 13
    result = dict(scope='All imported DHJ resources and source calls; no game execution or inferred wall-clock frame rate',
                  packages=report, sourceProfiles=dict(source_profiles),
                  summary=dict(packages=len(report), resources=sum(len(r['inventory']) for r in report),
                               classes=sum(i['member'].endswith('.class') for r in report for i in r['inventory']),
                               animationCalls=sum(len(r['animationCallsites']) for r in report),
                               opaqueModelFooterPolicy='Twenty-byte MBAC/MTRA footers are retained, not interpreted as media'))
    target = ROOT/'output/mobile-dhj-animation-audit/source-inventory.json'; target.parent.mkdir(exist_ok=True)
    target.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(result['summary']))


if __name__ == '__main__': main()

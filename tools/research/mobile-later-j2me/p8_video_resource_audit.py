"""Close the supplied P8 asset inventory for prerecorded-video applicability.

Reuses previously verified scene/body/pose routes; independently closes the
remaining font/menu/gameplay schemas. Retains every payload and source hash,
literal loader and destination-field consumer. No Java/game code executes.
"""
import collections
import hashlib
import json
import pathlib
import re
import struct
import zipfile
from p8_canvas_audit import class_file
from media_api_census import utf8_constants
from resource_census import read_bundle, identify, inspect_strings


def digest(raw): return hashlib.sha256(raw).hexdigest()
def ints(raw):
    assert len(raw) % 4 == 0
    return struct.unpack('>' + 'i' * (len(raw) // 4), raw)


def font_glyphs(raw):
    flags, width, height, format_byte, reserved, count = struct.unpack_from('>HHHBBB', raw)
    assert flags == 4 and format_byte == 0x18 and reserved == 0 and count == 100
    assert raw[9:13] == b'\x01\0\0\0'
    offset, decoded_pixels = 13, 0
    for index in range(count):
        x, y, right, bottom, image_index, reserved, length = struct.unpack_from('>6BH', raw, offset)
        offset += 8; encoded = raw[offset:offset + length]; offset += length
        assert len(encoded) == length and reserved == 0 and image_index == index
        w, h = width - right, height - bottom
        assert 0 < w <= width and 0 < h <= height and x <= width and y <= height
        commands = struct.unpack_from('>H', encoded)[0]
        assert commands > 0 and 2 + commands * 2 <= len(encoded)
        operations = encoded[2:2 + commands]; sizes = encoded[2 + commands:2 + commands * 2]
        assert sizes[-1] == 0 and 0 not in sizes[:-1]
        position, pixels = 2 + commands * 2, []
        for number, (op, size) in enumerate(zip(operations, sizes)):
            if size == 0:
                assert number == commands - 1
                break
            assert op in (0, 1)
            stored = size if op == 0 else 1
            assert position + stored <= len(encoded)
            values = encoded[position:position + stored]; position += stored
            pixels.extend(values if op == 0 else values * size)
        assert position == len(encoded) and len(pixels) == w * h and set(pixels) <= {0, 1}
        decoded_pixels += len(pixels)
    assert offset == len(raw)
    return dict(glyphs=count, width=width, height=height, decodedPixels=decoded_pixels)


def menu(raw):
    data = ints(raw); offset, records = 0, []
    while offset < len(data):
        count = data[offset + 2]; length = 4 + (count + 2) * 4
        assert count >= 0 and offset + length <= len(data)
        records.append(dict(integerOffset=offset, itemCount=count, integerLength=length))
        offset += length
    assert offset == len(data) and len(records) == 23
    return dict(records=records, integers=len(data))


def source_methods(raw):
    methods = class_file(raw)
    return methods, {tuple(method[:2]): method for method in methods}


def main():
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    result, totals, proof, source_cache = [], collections.Counter(), {}, {}
    for row in corpus:
        package = row['package']; assert digest(pathlib.Path(row['path']).read_bytes()) == package
        metadata, resources, loose, classes, media = {}, {}, [], {}, []
        with zipfile.ZipFile(row['path']) as jar:
            assert jar.testzip() is None
            for name in jar.namelist():
                if name.endswith('/'): continue
                raw = jar.read(name)
                if re.fullmatch(r'res[0-9]*\.raw', name):
                    for item in read_bundle(raw):
                        rid = item['id']; assert rid not in resources
                        resources[rid] = raw[item['offset']:item['offset'] + item['length']]
                        metadata[rid] = dict(**item, archive=name, sha256=digest(resources[rid]))
                    totals['bundles'] += 1
                    continue
                kind, detail = identify(raw), None
                if name.endswith('.class'):
                    constants = utf8_constants(raw)
                    assert not any('VideoControl' in value or value.lower().startswith('video/') for value in constants)
                    if digest(raw) not in source_cache: source_cache[digest(raw)] = source_methods(raw)
                    method_data = source_cache[digest(raw)]
                    classes[name[:-6]] = (digest(raw), *method_data)
                    calls = [dict(method=method[:2], offset=ins['offset'], target=ins['ref'])
                             for method in method_data[0] for ins in method[2] if ins['ref'] and
                             (ins['ref'][0].startswith('javax/microedition/media/') or
                              ins['ref'][0].startswith('com/nokia/mid/sound/'))]
                    media.append(dict(entry=name, sha256=digest(raw),
                        mimeConstants=sorted({value for value in constants if value.startswith('audio/')}), calls=calls))
                    totals['classes'] += 1
                elif name == 'table.raw':
                    assert int.from_bytes(raw[:4], 'big') == len(raw) - 4 and len(raw) % 2 == 0
                    kind = 'bundle-route-table'; detail = dict(pairs=(len(raw) - 4) // 2)
                elif re.fullmatch(r'sr(?:_[a-z]+)?\.ini', name):
                    kind = 'language-string-table'; detail = dict(strings=inspect_strings(raw, False))
                elif name == 'url.dat':
                    assert raw == b'\0'; kind = 'empty-url-directory'
                elif name == 'META-INF/MANIFEST.MF' or name.endswith('.jad'):
                    assert raw.startswith(b'Manifest-Version: 1.0')
                    raw.decode('utf-8'); kind = 'MIDlet-text-metadata'
                else: assert kind in ('png', 'midi'), (package, name, kind)
                loose.append(dict(name=name, kind=kind, length=len(raw), sha256=digest(raw), detail=detail))
                totals['loose-' + kind] += 1

        base = row['base']; coverage = {}
        def mark(rid, role):
            assert rid in resources, (package, rid, role)
            coverage.setdefault(rid, role)
        for rid, item in metadata.items():
            if item['format'] in ('png', 'midi', 'empty'): mark(rid, item['format'])
            elif item['type'] == 2: mark(rid, 'verified-nokia-ota')
        for delta in range(-8, 5): mark(base + delta, 'verified-body-pose-path-resource')
        reduced = base + 11 in resources and len(resources[base + 11]) == 20 and ints(resources[base + 11]) == tuple(range(base, base + 5))
        individual = reduced and len(resources.get(base + 106, b'')) == 40
        remap = {15:10,16:11,17:12,18:13,19:14,30:106 if individual else 23,31:24,
                 32:107 if individual else 25,33:108 if individual else 26} if reduced else {}
        rid = lambda offset: base + remap.get(offset, offset)
        for offset in (15,16,17,18,19,30,32,33): mark(rid(offset), 'verified-scene-table')
        for identifier in ints(resources[rid(15)]):
            if identifier != -1: mark(identifier, 'verified-scene-placements')
        for identifier in ints(resources[rid(30)]):
            if identifier == -1: continue
            mark(identifier, 'verified-image-id-table' if individual else 'verified-packed-image-bank')
            if individual:
                for image in ints(resources[identifier]):
                    if image != -1: mark(image, 'verified-individual-indexed-image')
        if not individual:
            mark(rid(31), 'verified-scene-table')
            for identifier in ints(resources[rid(31)]):
                if identifier != -1: mark(identifier, 'verified-image-offset-table')

        residual = {identifier: raw for identifier, raw in resources.items() if identifier not in coverage}
        final_offset = 109 if individual else 27 if reduced else 34
        menu_id, font_registry_id = base + final_offset, base + final_offset + 1
        details = {menu_id: menu(residual[menu_id])}
        registry = ints(residual[font_registry_id]); assert registry[0] == len(registry) and len(registry) in (1, 11)
        details[font_registry_id] = dict(integers=list(registry))
        roles = {16:'locale-codes', menu_id:'menu-integer-records', font_registry_id:'font-registry'}
        assert residual[16] in (b'en', b'enfritdees')
        if len(registry) == 11:
            assert registry[1] == 655872 and registry[6] == 100 and registry[7] == 1
            glyph_id, palette_id = registry[2:4]
            glyph = residual[glyph_id]; palette = residual[palette_id]
            assert len(palette) == 1 + (palette[0] + 1) * 3 and palette[0] == 1
            details[glyph_id] = font_glyphs(glyph)
            roles.update({glyph_id:'bitmap-font-rle-glyphs', palette_id:'bitmap-font-palette'})
            glyph_maps = [(identifier, raw) for identifier, raw in residual.items()
                          if len(raw) == 141 and raw[:4] == b'\0\0\0\x01']
            assert len(glyph_maps) == 1
            identifier, raw = glyph_maps[0]; size = int.from_bytes(raw[4:6], 'big')
            assert 6 + size + 4 == len(raw)
            text = raw[6:6 + size].decode('utf-8'); assert len(text) == 97 <= registry[6]
            roles[identifier] = 'bitmap-font-character-metrics'
            details[identifier] = dict(registryIndex=1, characters=text, metrics=list(struct.unpack('>4b', raw[-4:])))
        scores = [(identifier, raw) for identifier, raw in residual.items() if len(raw) == 120]
        tricks = [(identifier, raw) for identifier, raw in residual.items() if len(raw) == 212]
        assert len(scores) == len(tricks) == 1
        score_id, raw = scores[0]; details[score_id] = dict(thresholds=list(struct.unpack('>60H', raw)))
        roles[score_id] = 'score-thresholds-12-by-5'
        trick_id, raw = tricks[0]; assert 4 + sum(raw[:4]) * 4 == len(raw)
        details[trick_id] = dict(groupCounts=list(raw[:4]), records=[list(struct.unpack('>4b', raw[p:p+4])) for p in range(4,len(raw),4)])
        roles[trick_id] = 'trick-name-duration-flags-table'
        assert roles.keys() == residual.keys(), (package, sorted(residual.keys() - roles.keys()))

        def direct_consumer(identifier, descriptor, owner):
            class_hash, methods, _ = classes[owner]; matches = []
            for method in methods:
                for index, ins in enumerate(method[2][:-1]):
                    call = method[2][index + 1]
                    if ins['literal'] != identifier or not call['ref'] or call['ref'][0] != 'z' or call['ref'][2] != descriptor: continue
                    following = method[2][index + 2] if index + 2 < len(method[2]) else None
                    destination = following['ref'] if following and following['op'] in (179,181) else None
                    consumers = [item for item in methods if destination and any(op['ref'] == destination and op['op'] in (178,180) for op in item[2])]
                    method_hash = digest(json.dumps(method, separators=(',',':')).encode()); proof.setdefault(method_hash, method)
                    consumer_hashes = []
                    for consumer in consumers:
                        hashed = digest(json.dumps(consumer, separators=(',',':')).encode()); proof.setdefault(hashed, consumer)
                        consumer_hashes.append(dict(method=consumer[:2], sha256=hashed))
                    matches.append(dict(classSha256=class_hash, method=method[:2], bytecodeOffset=ins['offset'],
                        loader=call['ref'], destination=destination, methodSha256=method_hash, fieldConsumers=consumer_hashes))
            assert matches, (package, identifier, descriptor, owner)
            return matches
        evidence = {
            16: direct_consumer(16, '(I)[S', 'a'),
            score_id: direct_consumer(score_id, '(I)[S', 'a'),
            trick_id: direct_consumer(trick_id, '(I)[B', 'a'),
            menu_id: direct_consumer(menu_id, '(I)[I', 'a'),
            font_registry_id: direct_consumer(font_registry_id, '(I)[I', 'z')}
        if len(registry) == 11:
            map_id = next(identifier for identifier, role in roles.items() if role == 'bitmap-font-character-metrics')
            evidence[map_id] = direct_consumer(map_id, '(I)I', 'a')
            evidence[glyph_id] = evidence[palette_id] = dict(registryResource=font_registry_id, registryIndices=[2,3])
        for identifier, role in roles.items(): mark(identifier, role)
        assert coverage.keys() == resources.keys()
        totals.update(coverage.values()); totals['bundled-resources'] += len(resources)
        result.append(dict(package=package,path=row['path'],base=base,classes={name:info[0] for name,info in classes.items()},
            resources=[dict(**metadata[identifier],role=coverage[identifier],detail=details.get(identifier),
                            source=evidence.get(identifier)) for identifier in sorted(resources)],loose=loose,media=media))
        print(package[:12], len(resources), 'resources fully classified;', len(residual), 'remaining tables/fonts closed', flush=True)
    assert len(result) == 88 and totals['bundled-resources'] == 8815
    report = dict(packages=88,counts=dict(totals),variants=result,sourceProof=proof)
    pathlib.Path('output/mobile-p8-video-resource-audit.json').write_text(json.dumps(report,indent=2))
    print(json.dumps(dict(totals),indent=2))


if __name__ == '__main__': main()

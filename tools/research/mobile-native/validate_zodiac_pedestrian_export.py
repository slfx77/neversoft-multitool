#!/usr/bin/env python3
"""Actual pedestrian CLI checks against original-byte raster/clock references.

Runs only the multitool with --run, never game code. Checks full source metadata,
all exported RGBA pixels and tile submission decisions, every selected native
clock state, source aliases and unchanged adjacent originals.
"""
import argparse
import base64
import json
from pathlib import Path
import struct
import subprocess

from PIL import Image
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, ARM_SHA
from inspect_zodiac_pedestrian_bank import BANK_SHA
from zodiac_pedestrian_clock_reference import advance
from validate_zodiac_pose_export import sha


def jobs_for(clock):
    jobs = [dict(name='full-bank', config=None, clip=None, updates=None, step=None)]
    for config in clock['configs']:
        for clip in config['clips']:
            first = (clip['count'] * 256 + clip['step'] - 1) // clip['step']
            period = ((clip['count'] - clip['restart']) * 256 + clip['step'] - 1) // clip['step']
            updates = sorted({0, 1, 2, first - 1, first, first + 1, first + period - 1, first + period, first + period + 1})
            jobs.append(dict(name=f'config_{config["index"]:02}_clip_{clip["index"]:02}', config=config['index'],
                             clip=clip['index'], updates=[0] + updates, step=None))
    jobs += [dict(name='config-only', config=0, clip=None, updates=None, step=None),
             dict(name='explicit-hold', config=0, clip=0, updates=[0, 1, 2, 65536], step=0),
             dict(name='explicit-fractional', config=1, clip=0, updates=[0, 1, 2, 3, 4, 5], step=513),
             dict(name='outside-clip-available', config=1, clip=2, updates=[0, 1, 2, 3], step=-1),
             dict(name='unavailable-late-frame', config=0, clip=0, updates=[0, 1], step=-1)]
    return jobs


def timeline_for(job, clock, census):
    if job['clip'] is None:
        return None
    config = clock['configs'][job['config']]
    clip = config['clips'][job['clip']]
    table = census['tables'][config['frameTableIndex']]
    physical = {frame['offset']: frame['index'] for frame in census['frames']}
    step = clip['step'] if job['step'] is None else job['step']
    cursor, crossed, current = 0, False, 0
    samples = []
    for at in job['updates']:
        while current < at:
            cursor, crossed = advance(cursor, step, clip['count'], clip['restart'])
            current += 1
        tick = cursor >> 8
        reference = clip['first'] + tick
        available = 0 <= reference < len(table['frameOffsets'])
        offset = table['frameOffsets'][reference] if available else None
        samples.append(dict(update=at, state=dict(cursor=cursor, step=step, crossedEnd=crossed), tick=tick,
                            frameReferenceIndex=reference, physicalFrameIndex=physical[offset] if available else None,
                            frameOffset=offset, withinClip=0 <= tick < clip['count'], drawFlags=clip['drawFlags'],
                            status='selected' if available else 'unavailable-native-frame'))
    return dict(configIndex=job['config'], clipIndex=job['clip'], step=step,
                stepOverridden=job['step'] is not None, samples=samples)


def check_source(source, carrier, offset, size):
    assert source['offset'] == offset and source['size'] == size
    raw = carrier[offset:offset + size]
    assert source['sha256'] == sha(raw) and base64.b64decode(source['data']) == raw


def check_metadata(manifest, arm, bank, census, clock, raster):
    assert manifest['schemaVersion'] == 1 and manifest['armSha256'] == ARM_SHA
    assert len(manifest['frameTables']) == 31 and len(manifest['frames']) == 583 and len(manifest['configs']) == 31
    by_offset = {frame['offset']: frame['index'] for frame in census['frames']}
    for actual, expected in zip(manifest['frameTables'], census['tables']):
        assert actual['index'] == expected['index'] and actual['loaderLiteralOffset'] == expected['literalOffset']
        check_source(actual['loader'], arm, expected['loaderOffset'], 0x48)
        check_source(actual['source'], arm, expected['tableOffset'], len(expected['frameOffsets']) * 4)
        assert actual['frameOffsets'] == expected['frameOffsets']
        assert actual['physicalFrames'] == [by_offset[offset] for offset in expected['frameOffsets']]
    for actual, expected in zip(manifest['frames'], census['frames']):
        assert actual['index'] == expected['index']
        check_source(actual['source'], bank, expected['offset'], expected['length'])
        assert [actual['widthTiles'], actual['heightTiles']] == expected['dimensionBytes']
        for key in ('tileCount', 'componentCount', 'opaqueHeaderWord'):
            assert actual[key] == expected[key]
        assert len(actual['components']) == expected['componentCount']
        for a, e in zip(actual['components'], expected['components']):
            assert a['index'] == e['index']
            check_source(a['source'], bank, e['offset'], 8)
            for field, other in [('tileWidth', 'tileWidth'), ('tileHeight', 'tileHeight'), ('tileCount', 'tiles'),
                                 ('storedOrder', 'storedOrder'), ('attribute0', 'packedAttribute0'),
                                 ('attribute1', 'packedAttribute1'), ('tileOffset', 'tileOffset')]:
                assert a[field] == e[other]
    for actual, expected in zip(manifest['configs'], clock['configs']):
        assert actual['index'] == expected['index'] and actual['loaderLiteralOffset'] == expected['literalOffset']
        check_source(actual['source'], arm, expected['offset'], 24)
        assert actual['frameTableIndex'] == expected['frameTableIndex'] and actual['paletteIndex'] == expected['paletteIndex']
        assert (actual['frameTableOffset'], actual['clipTableOffset']) == tuple(expected['rawWords'][:2])
        assert len(actual['clips']) == len(expected['clips'])
        for a, e in zip(actual['clips'], expected['clips']):
            assert a['index'] == e['index']; check_source(a['source'], arm, e['offset'], 12)
            for field, other in [('step', 'step'), ('firstFrameReference', 'first'), ('tickCount', 'count'),
                                 ('restartTick', 'restart'), ('drawFlags', 'drawFlags')]:
                assert a[field] == e[other]
    check_source(manifest['paletteSource'], arm, 0x92198, 320)
    assert len(manifest['palette']) == 160
    for i, color in enumerate(manifest['palette']):
        raw = struct.unpack_from('<H', arm, 0x92198 + i * 2)[0]
        red, green, blue = raw & 31, raw >> 5 & 31, raw >> 10 & 31
        assert color == dict(rgb555=raw, rgb565=raster['paletteRgb565'][i], r=red << 3 | red >> 2,
                             g=green << 3 | green >> 3, b=blue << 3 | blue >> 2)
    assert len(manifest['placements']) == 9
    for actual, expected in zip(manifest['placements'], clock['levels']):
        for field in ('index', 'name', 'parentOffset', 'headerOffset'):
            assert actual[field] == expected[field]
        check_source(actual['source'], arm, expected['tableOffset'], expected['terminalOffset'] - expected['tableOffset'] + 36)
        check_source(actual['terminator'], arm, expected['terminalOffset'], 36)
        assert len(actual['records']) == len(expected['records'])
        for a, e in zip(actual['records'], expected['records']):
            check_source(a['source'], arm, e['offset'], 36)
            for field in ('index', 'configIndex', 'selectorByte1', 'selectorHalfword8', 'word28'):
                assert a[field] == e[field]
            assert [a['storedX'], a['storedY'], a['storedZ']] == e['storedXYZ']
            assert [a['rawX'], a['rawY'], a['rawZ']] == e['rawXYZ']


def expected_images(job, timeline, clock, census):
    selected = []
    if timeline is not None:
        selected = [(job['config'], sample['frameReferenceIndex'], sample['physicalFrameIndex'], sample['drawFlags'])
                    for sample in timeline['samples']]
    else:
        physical = {frame['offset']: frame['index'] for frame in census['frames']}
        for config in clock['configs']:
            if job['config'] is not None and config['index'] != job['config']:
                continue
            table = census['tables'][config['frameTableIndex']]
            flags = sorted({clip['drawFlags'] for clip in config['clips']})
            for offset in sorted(set(table['frameOffsets'])):
                reference = table['frameOffsets'].index(offset)
                selected += [(config['index'], reference, physical[offset], flag) for flag in flags]
    unique = {}
    for config, reference, physical, flags in selected:
        key = (config, physical, flags)
        unique.setdefault(key, reference)
    return unique


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-pedestrian-smoke'))
    parser.add_argument('--dll', type=Path)
    parser.add_argument('--run', action='store_true')
    parser.add_argument('--plan', action='store_true')
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    assert not args.output.resolve().is_relative_to(contents.resolve())
    prc, archive = next(contents.rglob('*.prc')), next(contents.rglob('THSL.dat'))
    originals = {path: sha(path.read_bytes()) for selected in (prc, archive) for path in selected.parent.iterdir() if path.is_file()}
    arm, resource_offset, resource_size = arm_resource(prc.read_bytes())
    assert sha(arm) == ARM_SHA
    member_at, encoded = next((at, raw) for name, at, raw in lvc_members(contents) if name == 'peddata.lvc')
    bank = decode_lvc(encoded)[0]; assert sha(bank) == BANK_SHA
    census = json.loads(Path('output/mobile-zodiac-pedestrian-bank/census.json').read_text())
    clock = json.loads(Path('output/mobile-zodiac-pedestrian-clock-reference/reference.json').read_text())
    raster = json.loads(Path('output/mobile-zodiac-pedestrian-raster-reference/reference.json').read_text())
    references = {(row['table'], row['frame'], (int(row['flipX']) << 28) | (int(row['flipY']) << 29)): row for row in raster['records']}
    jobs = jobs_for(clock)
    timelines = {job['name']: timeline_for(job, clock, census) for job in jobs}
    rejected = {name for name, timeline in timelines.items() if timeline and any(row['physicalFrameIndex'] is None for row in timeline['samples'])}
    assert rejected == {'unavailable-late-frame'}
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / 'independent-plan.json').write_text(json.dumps(dict(jobs=jobs, timelines=timelines), indent=2) + '\n')
    if args.plan:
        print(json.dumps(dict(invocations=len(jobs), rejected=sorted(rejected),
                              images=sum(len(expected_images(job, timelines[job['name']], clock, census)) for job in jobs if job['name'] not in rejected),
                              clock_samples=sum(len(timeline['samples']) for name, timeline in timelines.items() if timeline and name not in rejected)), indent=2))
        return
    if args.run:
        assert args.dll and args.dll.is_file()
        for job in jobs:
            command = ['dotnet', str(args.dll), 'zodiac-pedestrians', str(prc), str(archive), '-o', str(args.output / job['name'])]
            if job['config'] is not None:
                command += ['--config', str(job['config'])]
            if job['clip'] is not None:
                command += ['--clip', str(job['clip']), '--updates', ','.join(map(str, job['updates']))]
            if job['step'] is not None:
                command += ['--step', str(job['step'])]
            result = subprocess.run(command, capture_output=True, text=True)
            (args.output / (job['name'] + '.log')).write_text(result.stdout + result.stderr)
            if job['name'] in rejected:
                assert result.returncode != 0 and not (args.output / job['name']).exists(), (job['name'], result.stdout, result.stderr)
            else:
                assert result.returncode == 0, (job['name'], result.stdout, result.stderr)
            print('rejected' if job['name'] in rejected else 'exported', job['name'], flush=True)
    records = []
    for job in jobs:
        if job['name'] in rejected:
            assert not (args.output / job['name']).exists()
            continue
        folder = args.output / job['name']
        manifest = json.loads((folder / 'zodiac-pedestrians-manifest.json').read_text())
        for key, path in [('prc', prc), ('archive', archive)]:
            assert manifest[key] == dict(name=path.name, sha256=originals[path], bytes=path.stat().st_size)
        assert manifest['armResourceOffset'] == resource_offset and manifest['armResourceSize'] == resource_size
        assert manifest['bankMember'] == dict(name='peddata.lvc', offset=member_at, storedBytes=len(encoded),
                                              decodedBytes=len(bank), decodedSha256=BANK_SHA)
        check_metadata(manifest, arm, bank, census, clock, raster)
        assert (folder / 'peddata.bin').read_bytes() == bank
        assert (folder / 'palette.bin').read_bytes() == arm[0x92198:0x92198 + 320]
        expected_timeline = timelines[job['name']]
        if expected_timeline is None:
            assert manifest['timeline'] is None and manifest['samples'] == []
        else:
            actual_timeline = manifest['timeline'].copy()
            assert actual_timeline.pop('timingPolicy') == manifest['timingPolicy']
            assert actual_timeline == expected_timeline, (job['name'], 'full clock state')
        expected = expected_images(job, expected_timeline, clock, census)
        image_keys, image_names = set(), {}
        pixels, draws = 0, 0
        for image in manifest['images']:
            key = (image['configIndex'], image['physicalFrameIndex'], image['drawFlags'])
            assert key in expected and key not in image_keys
            image_keys.add(key)
            config = clock['configs'][key[0]]
            table = census['tables'][config['frameTableIndex']]
            assert table['frameOffsets'][image['frameReferenceIndex']] == census['frames'][key[1]]['offset']
            row = references[(config['frameTableIndex'], key[1], key[2])]
            assert image['outputName'] == f'config_{key[0]:02}/frame_{key[1]:04}_flags_{key[2]:08x}.png'
            raw = (folder / image['outputName']).read_bytes()
            png = Image.open(folder / image['outputName']).convert('RGBA')
            assert sha(raw) == image['pngSha256']
            assert sha(png.tobytes()) == image['rgbaSha256'] == row['rgbaSha256']
            left, top, width, height = row['bounds']
            assert image['bounds'] == dict(left=left, top=top, width=width, height=height)
            assert png.size == (width, height)
            expected_draws = [dict(component=draw['component'], row=draw['tileRow'], column=draw['tileColumn'],
                                    sourceOffset=draw['sourceOffset'], x=draw['x'], y=draw['y'], flipX=draw['flipX'], flipY=draw['flipY'])
                              for draw in row['draws']]
            assert image['tileSubmissionOrder'] == expected_draws
            pixels += width * height; draws += len(expected_draws); image_names[key] = image['outputName']
        assert image_keys == set(expected)
        assert len(list(folder.rglob('*.png'))) == len(image_keys)
        if expected_timeline:
            expected_samples = [dict(sampleIndex=index, update=sample['update'],
                                     outputName=image_names[(job['config'], sample['physicalFrameIndex'], sample['drawFlags'])])
                                for index, sample in enumerate(expected_timeline['samples'])]
            assert manifest['samples'] == expected_samples
        records.append(dict(name=job['name'], images=len(image_keys), pixels=pixels, tile_decisions=draws,
                            clock_samples=0 if expected_timeline is None else len(expected_timeline['samples'])))
        print('verified', job['name'], len(image_keys), flush=True)
    assert all(sha(path.read_bytes()) == expected for path, expected in originals.items())
    report = dict(invocations=len(jobs), successful_exports=len(records), rejected_plans=sorted(rejected),
                  clips=236, images=sum(row['images'] for row in records), pixels=sum(row['pixels'] for row in records),
                  tile_decisions=sum(row['tile_decisions'] for row in records), clock_samples=sum(row['clock_samples'] for row in records),
                  originals_unchanged=True, original_files=len(originals), records=records)
    (args.output / 'validation.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps({key: value for key, value in report.items() if key != 'records'}, indent=2))


if __name__ == '__main__':
    main()

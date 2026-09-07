#!/usr/bin/env python3
"""Verify actual Zodiac actor CLI bytes/layers against independent original-source references.

Only the multitool executes, never the game. Default jobs cover every authored
gameplay start, both mask initializer choices and all three explicit alternate
fixtures: 79 exported states (78 distinct states; Cellblock masks share a start).
"""
import argparse
import base64
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct
import subprocess

import numpy as np
from PIL import Image, ImageDraw
from inspect_zodiac_actor_scene import pose_bytes
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource
from inspect_zodiac_model_poses import model_payloads
from inspect_zodiac_scenes import read_scene, render
from validate_zodiac_pose_export import hawk_rgba


def sha(data): return hashlib.sha256(data).hexdigest()
def xyz(row): return [row['x'], row['y'], row['z']]
def decoded(value): return base64.b64decode(value)


def pose_reference(actual):
    parts = []
    for part in actual['parts']:
        rigid = part['rigidPose']
        parts.append(dict(part=part['partIndex'], sourceOffset=part['sourceOffset'], alternate=part['alternate'],
            rigid=None if rigid is None else dict(offset=rigid['offset'], translation=rigid['translation'],
                opaque=rigid['opaque'], packedRotation=rigid['packedRotation']),
            rasterMatrix=part['rasterMatrix'], rasterOrigin=part['rasterOrigin'], vertices=part['vertices']))
    faces = [dict(part=face['partIndex'], partFaceIndex=face['partFaceIndex'], sourceOffset=face['sourceOffset'],
                  rawHex=decoded(face['data']).hex(), corners=face['corners'], area=face['area'],
                  depth=face['depth'], culled=face['culled']) for face in actual['faces']]
    return dict(frame=actual['frame'], frameOffset=actual['frameOffset'], rawFrameHeader=decoded(actual['frameHeader']).hex(),
        orientationQ30=actual['orientationQ30'], rasterMatrix=actual['rasterMatrix'], rasterOrigin=actual['rasterOrigin'],
        parts=parts, faces=faces, drawOrder=actual['drawOrder'])


def jobs(reference):
    by_start = {(row['level'], row['start']['index']): row for row in reference['rows']}
    jobs, covered = [], set()
    for mask in (1, 2):
        expected = []
        for level in (0, 1, 2, 3, 4, 5, 6, 8):
            row = next(row for row in reference['rows'] if row['level'] == level and row['start']['flags'] & mask)
            expected.append(row); covered.add((level, row['start']['index']))
        jobs.append((f'mask{mask}', [] if mask == 1 else ['--start-mask', str(mask)], expected))
    for key, row in by_start.items():
        if key not in covered:
            jobs.append((f"start_{row['name']}_{key[1]:02}", ['--level', str(key[0]), '--start-index', str(key[1])], [row]))
    for row in reference['extras']:
        op = row['options']
        args = ['--level', str(op['level']), '--position', ','.join(map(str, op['rawPosition'])),
                '--heading', str(op['heading']), '--frame', str(op['frame']), '--outfit', str(op['outfit']),
                '--board', str(op['board']), '--actor-state', str(op['actorState']), '--gates', '4=1,5=0']
        jobs.append((row['name'], args, [row]))
    return jobs


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path)
    parser.add_argument('--run', action='store_true')
    parser.add_argument('--reference', type=Path, default=Path('output/mobile-zodiac-actor-lookahead-reference/reference.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-actor-smoke'))
    args = parser.parse_args()
    reference = json.loads(args.reference.read_text())
    assert reference['nativeBoundedLookahead']
    contents = zodiac_contents(Path('Sample/Builds/mobile-catalog.json'))
    prc, archive = next(contents.rglob('*.prc')), next(contents.rglob('THSL.dat'))
    originals = sorted({path for directory in (prc.parent, archive.parent) for path in directory.iterdir() if path.is_file()})
    original_hashes = {str(path): sha(path.read_bytes()) for path in originals}
    arm, _, _ = arm_resource(prc.read_bytes())
    assert sha(arm) == reference['armSha256']
    resources = {name: decode_lvc(raw)[0] for name, _, raw in lvc_members(contents)}
    model = next(data for index, _, data in model_payloads(resources['modldata.lvc']) if index == 0)
    default_texture = hawk_rgba(resources['textures.lvc'])
    plan = jobs(reference); args.output.mkdir(parents=True, exist_ok=True)
    if args.run:
        assert args.dll and args.dll.is_file()
        for name, extra, _ in plan:
            command = ['dotnet', str(args.dll), 'zodiac-actor-scene', str(prc), str(archive), '-o', str(args.output / name), *extra]
            result = subprocess.run(command, capture_output=True, text=True)
            (args.output / (name + '.log')).write_text(result.stdout + result.stderr)
            assert result.returncode == 0, (name, result.stdout, result.stderr)
            print('exported', name, flush=True)
    manifests, records = {}, []
    for name, _, expected_rows in plan:
        folder = args.output / name
        actual = json.loads((folder / 'zodiac-actor-scene-manifest.json').read_text())
        assert actual['schemaVersion'] == 1
        assert actual['armSha256'] == reference['armSha256']
        assert actual['modelSha256'] == reference['modelSha256']
        assert actual['textureBankSha256'] == reference['textureBankSha256']
        assert actual['prc']['sha256'] == original_hashes[str(prc)]
        assert actual['archive']['sha256'] == original_hashes[str(archive)]
        assert actual['rasterPolicy'] == reference['rasterPolicy']
        assert 'not a recovered initial animation' in actual['limitations']
        assert 'heading' in actual['orientationPolicy']
        assert (folder / 'model_00.s3d').read_bytes() == model
        assert len(actual['actors']) == len(expected_rows)
        texture_hash = sha(Image.open(folder / 'texture.png').convert('RGBA').tobytes())
        assert texture_hash == expected_rows[0].get('textureRgbaSha256', sha(default_texture))
        for scene in actual['scenes']:
            assert scene['decodedSha256'] == sha(resources[scene['member']])
            table = next((name, offset, raw) for name, offset, raw in lvc_members(contents) if name == scene['member'])
            assert table[1] == scene['offset'] and len(table[2]) == scene['storedBytes']
        manifests[name] = actual
        for row, actor in zip(expected_rows, actual['actors']):
            assert sha(pose_bytes(pose_reference(actor['pose']))) == row['poseSha256'], name
            assert xyz(actor['visualPosition']) == row['visualPosition']
            for prop in ('fixedU', 'fixedV', 'fixedDepth', 'imageX', 'imageY', 'occlusionDepth'):
                key = ''.join(('_' + c.lower()) if c.isupper() else c for c in prop)
                assert actor['projection'][prop] == row['projection'][key]
            assert decoded(actor['initializerGates']) == bytes(reference['initializerGates'])
            expected_gates = reference['initializerGates'].copy()
            for key, value in row['options'].get('gateOverrides', {}).items(): expected_gates[int(key)] = value
            assert decoded(actor['selectedGates']) == bytes(expected_gates)
            if 'start' in row:
                expected_start = row['start']; selected = actor['selectedStart']
                assert selected['index'] == expected_start['index'] and selected['offset'] == expected_start['offset']
                assert decoded(selected['data']).hex() == expected_start['rawHex']
                assert xyz(actor['rawPosition']) == expected_start['rawPosition']
                assert actor['heading'] == expected_start['heading']
            else:
                assert actor['selectedStart'] is None and xyz(actor['rawPosition']) == row['options']['rawPosition']
                assert actor['heading'] == row['options']['heading']
            starts = actor['starts']
            assert decoded(starts['data']) == arm[starts['offset']:starts['terminalOffset'] + 4]
            for start in starts['records']:
                assert decoded(start['data']) == arm[start['offset']:start['offset'] + 16]
                assert xyz(start['rawPosition']) == [value << 8 for value in struct.unpack_from('<3h', arm, start['offset'] + 8)]
            outfit = actor['outfit']
            assert tuple(outfit['rawWords']) == struct.unpack_from('<9I', arm, outfit['recordOffset'])
            for part in outfit['parts'] + [actor['board']['part']]:
                assert struct.unpack_from('<3I', arm, part['recordOffset']) == (part['part'], part['artDescriptorOffset'], part['paletteDescriptorOffset'])
            expected_mask, actual_mask = row['occlusion'], actor['occlusion']
            for field in ('status', 'topLeft', 'alignedTopLeft', 'lookupSize', 'phase', 'cell', 'u', 'depth', 'selectedObject'):
                assert actual_mask[field] == expected_mask[field], (name, field)
            assert len(actual_mask['visited']) == len(expected_mask['visited'])
            for expected, decision in zip(expected_mask['visited'], actual_mask['visited']):
                assert decision['objectIndex'] == expected['index']
                for field in ('gateIndex', 'enabled', 'profileRelativeOffset', 'predicate'): assert decision[field] == expected[field]
                assert decoded(decision['data']).hex() == expected['rawHex']
                assert decoded(decision['profileData']) == arm[decision['profileOffset']:decision['profileOffset'] + len(decoded(decision['profileData']))]
                extra = decision['lookahead']; expected_extra = expected['lookahead']
                assert (extra is None) == (expected_extra is None)
                if extra:
                    assert extra['offset'] == expected_extra['offset']
                    assert decoded(extra['data']).hex() == expected_extra['rawHex']
                    assert decoded(extra['data']) == arm[extra['offset']:extra['offset'] + 4]
                    assert [extra['deltaU'], extra['deltaV']] == [expected_extra['deltaU'], expected_extra['deltaV']]
            sub = folder / actor['name']
            for file, field in [('actor.png', 'actorRgbaSha256'), ('actor-visible.png', 'visibleActorRgbaSha256')]:
                picture = Image.open(sub / file).convert('RGBA')
                assert picture.size == (64, 64) and sha(picture.tobytes()) == row[field] == actor[field], (name, file)
            mask = Image.open(sub / 'occlusion.png').convert('RGBA')
            assert mask.size == (64, 64)
            mask_bytes = mask.getchannel('A').tobytes()
            assert sha(mask_bytes) == row['maskSha256'] == actor['maskSha256']
            assert mask.tobytes() == bytes(channel for value in mask_bytes for channel in [value] * 4)
            records.append(dict(job=name, name=actor['name'], level=actor['level'], folder=str(sub), metadata=actor,
                                sourcePoseSha256=row['poseSha256']))
    # Decode each original baked scene once; compare the entire exported background
    # and composite, rather than just the small rider crop.
    contacts = []
    for level in (0, 1, 2, 3, 4, 5, 6, 8):
        selected = [row for row in records if row['level'] == level]
        name = selected[0]['name']; source = resources[name + '.lvc']
        background = render(source, read_scene(source)).convert('RGBA')
        background_hash = sha(background.tobytes())
        for row in selected:
            folder = Path(row['folder']); metadata = row['metadata']
            actual_background = Image.open(folder / 'background.png').convert('RGBA')
            assert actual_background.size == background.size and sha(actual_background.tobytes()) == background_hash
            del actual_background
            expected = background.copy(); actor = Image.open(folder / 'actor-visible.png').convert('RGBA')
            top_left = metadata['occlusion']['topLeft']
            expected.paste(actor, tuple(top_left), actor.getchannel('A'))
            actual = Image.open(folder / 'composite.png').convert('RGBA')
            assert actual.size == expected.size and actual.tobytes() == expected.tobytes(), row['job']
            row['backgroundRgbaSha256'] = background_hash; row['compositeRgbaSha256'] = sha(actual.tobytes())
            row['actorRgbaSha256'] = metadata['actorRgbaSha256']
            row['maskSha256'] = metadata['maskSha256']
            row['maskStatus'] = metadata['occlusion']['status']; row['selectedObject'] = metadata['occlusion']['selectedObject']
            row['coveredActorPixels'] = metadata['coveredActorPixels']
            row['literalLookaheads'] = sum(value['lookahead'] is not None for value in metadata['occlusion']['visited'])
            if row['job'] == 'mask1':
                x, y = top_left
                crop = actual.crop((x - 96, y - 64, x + 160, y + 128)).resize((768, 576), Image.Resampling.NEAREST)
                crop.save(args.output / (name + '-preview.png'))
                contacts.append((name, crop.resize((512, 384), Image.Resampling.NEAREST)))
            row.pop('metadata')
            print('verified', row['job'], name, row['maskStatus'], flush=True)
        del background
    contact = Image.new('RGB', (512 * 2, (384 + 24) * 4), (24, 24, 24)); draw = ImageDraw.Draw(contact)
    for index, (name, picture) in enumerate(contacts):
        x, y = index % 2 * 512, index // 2 * 408
        contact.paste(picture, (x, y + 24)); draw.text((x + 8, y + 5), name, fill='white')
    contact.save(args.output / 'all-levels-contact.png')
    assert all(sha(Path(path).read_bytes()) == expected for path, expected in original_hashes.items())
    summary = dict(invocations=len(plan), exports=len(records), distinctAuthoredStarts=75, explicitAlternateStates=3,
        sourcePreserved=True, originals=original_hashes, statusCounts=dict(Counter(row['maskStatus'] for row in records)),
        boundedLookaheadReads=sum(row['literalLookaheads'] for row in records), records=records,
        rasterPolicy=reference['rasterPolicy'], preview=str(args.output / 'all-levels-contact.png'))
    (args.output / 'validation.json').write_text(json.dumps(summary, indent=2) + '\n')
    print(json.dumps({key: value for key, value in summary.items() if key not in ('records', 'originals')}, indent=2))


if __name__ == '__main__': main()

"""Independent exhaustive native timing/placement reference for eight P8 paths.

Uses NumPy whole-vector int32 arithmetic, distinct from the scalar C# sampler.
Every integer millisecond of every ordinary authored clip segment is hashed as
eight little-endian int32 fields. Complete selected rows and original segment
metadata are retained, as are all 440 original resource bindings.
"""
import hashlib
import json
from pathlib import Path
import sys
import zipfile
import numpy as np

ROOT = Path(__file__).resolve().parents[3]
FIELDS = ['elapsedMilliseconds', 'pathMilliseconds', 'unwrappedPhase', 'requestedPhase',
          'normalizedPhase', 'playerX', 'playerY', 'mirror']


def sha(raw): return hashlib.sha256(raw).hexdigest()
def int32(array): return np.asarray(array).astype(np.int32).astype(np.int64)
def divide(value, denominator): return np.where(value < 0, -(np.abs(value) // denominator), value // denominator)


def sample_all(segment, mode):
    duration = segment['durationMilliseconds']; times = np.arange(duration + 1, dtype=np.int64)
    phase = int32(divide(int32(int32(times << 8) * segment['repetitions']), duration) << 8)
    requested = phase if segment['repetitions'] == 1 else phase & 65535
    normalized = requested & 65535 if mode == 0 else np.clip(requested, 0, 65535)
    positions = [int32(segment[start] + divide(int32(int32(segment[end] - segment[start]) * times), duration))
                 for start, end in [('startX', 'endX'), ('startY', 'endY')]]
    return np.column_stack((times, times + segment['startMilliseconds'], phase, requested, normalized,
        *positions, np.full(duration + 1, int(segment['mirrorX'])))).astype('<i4')


def main():
    audit = json.loads((ROOT / 'output/mobile-p8-animation-source-audit.json').read_text())
    paths, variants = {}, []
    for variant in audit['variants']:
        path = ROOT / variant['path']; assert sha(path.read_bytes()) == variant['packageSha256']
        data = json.loads((ROOT / 'output/mobile-p8-pose-reference' / (variant['packageSha256'] + '.json')).read_text())
        resources = {row['id']: row for row in data['resources']}
        clips = {reference['id']: next(clip for clip in data['clips'] if clip['offset'] == reference['clipOffset'])
                 for reference in data['clipReferences']}
        bindings = []
        with zipfile.ZipFile(path) as jar:
            assert sha(jar.read('a.class')) == variant['classSha256']
            for level in data['levels']:
                route = resources[level['resourceId']]
                raw = jar.read(route['archive'])[route['archiveOffset']:route['archiveOffset'] + route['encodedLength']]
                assert sha(raw) == route['sha256']
                bindings.append(dict(level=level['index'], resource=route))
                used_ids = sorted({segment['kind'] for strip in level['strips'] for segment in strip['segments'] if segment['kind'] >= 3})
                resolved_level = dict(level, resourceId=0)  # Routing ID is retained separately per location.
                resolved_clips = [dict(reference=next(reference for reference in data['clipReferences'] if reference['id'] == kind), clip=clips[kind])
                                  for kind in used_ids]
                if route['sha256'] in paths:
                    prior = paths[route['sha256']]
                    # Equal raw paths alone would not establish equal dependent
                    # clip modes, durations, displacement, keys or selectors.
                    assert resolved_level == prior['resolvedLevel']
                    assert resolved_clips == prior['resolvedClips']
                    continue
                segments, excluded = [], []
                for strip in level['strips']:
                    for index, segment in enumerate(strip['segments']):
                        if segment['kind'] < 3:
                            excluded.append(dict(strip=strip['index'], segmentIndex=index, segment=segment)); continue
                        clip = clips[segment['kind']]; assert clip['mode'] in (0, 2)
                        sampled = sample_all(segment, clip['mode']); duration = segment['durationMilliseconds']
                        selected = sorted({0, 1, (duration + 256 * segment['repetitions'] - 1) // (256 * segment['repetitions']),
                                           duration // 4, duration // 2, duration - 1, duration})
                        values = [dict(order=order, **{name: bool(value) if name == 'mirror' else int(value)
                                  for name, value in zip(FIELDS, sampled[time])}) for order, time in enumerate(selected)]
                        segments.append(dict(strip=strip['index'], segmentIndex=index, segment=segment,
                            clipMode=clip['mode'], samples=values, completeMillisecondSamples=len(sampled),
                            completeMillisecondSha256=sha(sampled.tobytes())))
                paths[route['sha256']] = dict(resourceSha256=route['sha256'], originalHex=raw.hex(),
                    referencePackage=variant['packageSha256'], level=level['index'], segments=segments,
                    runtimeSegments=excluded, resolvedLevel=resolved_level, resolvedClips=resolved_clips)
        variants.append(dict(packageSha256=variant['packageSha256'], path=variant['path'],
            classSha256=variant['classSha256'], bindings=bindings))
    count = sum(len(row['segments']) for row in paths.values())
    frames = sum(segment['completeMillisecondSamples'] for row in paths.values() for segment in row['segments'])
    assert (len(paths), len(variants), count, frames) == (8, 88, 1107, 824807)
    result = dict(binaryDigestFields=FIELDS, binaryDigestEncoding='Eight little-endian signed int32 values per row; mirror is0/1; rows ordered by every elapsed millisecond including both endpoints.',
        uniquePaths=len(paths), ordinarySegments=count, completeMillisecondSamples=frames,
        variants=variants, paths=list(paths.values()))
    target = ROOT / 'output/mobile-p8-animation-stage/P8AnimationTimeline.json'
    target.write_text(json.dumps(result, separators=(',', ':')) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(dict(paths=len(paths), variants=len(variants), ordinarySegments=count,
        completeMillisecondSamples=frames, jsonBytes=target.stat().st_size, sha256=sha(target.read_bytes())), indent=2))


if __name__ == '__main__': main()

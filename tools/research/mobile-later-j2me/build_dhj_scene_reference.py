#!/usr/bin/env python3
"""Independent authored DHJ track view as textured OBJ, with source-frame-zero poses.

This reference uses original JAR records and independently reconstructed bone
and fixed-point cell transforms. It executes no game code. OBJ materials are
portable previews; native Effect3D lighting and add/subtract are not simulated.
"""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import zipfile
import numpy as np
from PIL import Image
from inspect_dhj_tracks import parse
from inspect_mascot_capsule import mbac, mtra
from mascot_pose_reference import pose
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--track-index', type=int, default=0)
    parser.add_argument('--output', type=Path, default=Path('TestOutput/dhj-scene-reference'))
    args = parser.parse_args()
    transforms = json.loads(Path('output/mobile-dhj-transforms.json').read_text())
    census = json.loads(Path('output/mobile-dhj-tracks.json').read_text())
    package = census['loaders'][0]['packageSha256']
    source = mobile_package(package)
    if hashlib.sha256(source.read_bytes()).hexdigest() != package:
        raise ValueError('original package SHA')
    selected = [row for row in census['locations'] if row['packageSha256'] == package][args.track_index]
    reference, = [t for t in transforms['tracks'] if t['sha256'] == selected['sha256']]
    destination = args.output / Path(selected['member']).stem
    destination.mkdir(parents=True, exist_ok=True)
    objects, materials, models = [], {}, {}
    rows = []
    vertex_base = 1
    uv_base = 1
    normal_base = 1
    lines = ['mtllib scene.mtl']
    minimum, maximum = np.full(3, np.inf), np.full(3, -np.inf)
    triangles = 0
    with zipfile.ZipFile(source) as archive:
        def read(name):
            info = archive.getinfo(name)
            if info.file_size > 4 * 1024 * 1024:
                raise ValueError('announced resource exceeds four MiB')
            return archive.read(info)

        data = read(selected['member'])
        track = parse(data)
        if hashlib.sha256(data).hexdigest() != selected['sha256']:
            raise ValueError('track SHA')
        origin = np.array([track['startCell'][0] * 4096, 0, track['startCell'][1] * 4096])
        references = {item['offset']: item for cell in reference['cells'] for item in cell['models']}
        for cell in track['cells']:
            for placed in cell['models']:
                binding = track['models'][placed['modelIndex']]
                member = binding['model']
                if member not in models:
                    model = mbac(read(member))
                    action_member = member[:-5] + '.mtra'
                    action = mtra(read(action_member))['actions'][0] if action_member in archive.namelist() else None
                    sampled = pose(model, action, 0)
                    positions = np.frombuffer(base64.b64decode(sampled['positionsFloat64Base64']), dtype='<f8').reshape(-1, 3)
                    normals = np.frombuffer(base64.b64decode(sampled['normalsFloat64Base64']), dtype='<f8').reshape(-1, 3)
                    models[member] = model, positions, normals, sampled['patternMask']
                model, positions, normals, mask = models[member]
                native = references[placed['offset']]
                basis = np.asarray(native['basisFixed12'], dtype=np.float64) / 4096
                world = positions @ basis.T + np.asarray(native['worldTranslation']) - origin
                world_normals = normals @ basis.T
                if len(world_normals):
                    lengths = np.linalg.norm(world_normals, axis=1)
                    world_normals /= np.where(lengths > 0, lengths, 1)[:, None]
                minimum = np.minimum(minimum, world.min(axis=0)); maximum = np.maximum(maximum, world.max(axis=0))
                label = f"placement_{len(objects):04d}_{Path(member).stem}"
                lines.append('o ' + label)
                lines.extend('v %.12g %.12g %.12g' % tuple(v) for v in world)
                lines.extend('vn %.12g %.12g %.12g' % tuple(v) for v in world_normals)
                for polygon_index, polygon in enumerate(model['polygons']):
                    pattern = polygon['patternIndex']
                    if pattern and not mask & (1 << pattern):
                        continue
                    flags = polygon['material']
                    material_key = (binding['texture'], bool(flags & 1), flags & 6)
                    if material_key not in materials:
                        texture = Image.open(io.BytesIO(read(binding['texture'])))
                        if texture.mode != 'P' or texture.width * texture.height > 4 * 1024 * 1024:
                            raise ValueError('unexpected indexed texture profile')
                        rgba = np.array(texture.convert('RGBA'))
                        if flags & 1:
                            rgba[:, :, 3] = np.where(np.array(texture) == 0, 0, 255)
                        name = f'material_{len(materials):03d}'
                        filename = name + '.png'
                        Image.fromarray(rgba).save(destination / filename)
                        materials[material_key] = name, filename, texture.width, texture.height
                    material, _, width, height = materials[material_key]
                    lines.append('usemtl ' + material)
                    for u, v in polygon['uv']:
                        lines.append('vt %.12g %.12g' % (u / width, 1 - v / height))
                    for corners in ([0, 1, 2], [2, 1, 3]) if len(polygon['indices']) == 4 else ([0, 1, 2],):
                        face = []
                        for corner in corners:
                            vertex = polygon['indices'][corner]
                            value = f'{vertex_base + vertex}/{uv_base + corner}'
                            if len(world_normals):
                                value += f'/{normal_base + vertex}'
                            face.append(value)
                        lines.append('f ' + ' '.join(face)); triangles += 1
                    rows.append(dict(placement=len(objects), sourcePolygon=polygon_index, materialFlags=flags))
                    uv_base += len(polygon['uv'])
                objects.append(dict(name=label, model=member, texture=binding['texture'], cell=cell['xy'],
                                    sourceOffset=placed['offset'], sourceFrame=0, patternMask=mask,
                                    basisFixed12=native['basisFixed12'], worldTranslation=native['worldTranslation']))
                vertex_base += len(world); normal_base += len(world_normals)
    (destination / 'scene.obj').write_text('\n'.join(lines) + '\n')
    material_lines = []
    for (_, _, blend), (name, filename, _, _) in materials.items():
        material_lines.extend([f'newmtl {name}', 'Kd 1 1 1', 'Ka 1 1 1', 'Ks 0 0 0', 'illum 1',
                               'd ' + ('0.5' if blend == 2 else '1'), f'map_Kd {filename}', ''])
    (destination / 'scene.mtl').write_text('\n'.join(material_lines))
    report = dict(packageSha256=package, member=selected['member'], trackSha256=selected['sha256'],
                  policy='All authored track model placements at source frame zero, relative to the starting cell. Sky is separately bound in the track manifest.',
                  bounds=[minimum.tolist(), maximum.tolist()], objects=objects, sourcePolygons=rows,
                  submittedTriangles=triangles, distinctBoundModels=len(models), materials=len(materials))
    (destination / 'scene-reference.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps(dict(output=str(destination), placements=len(objects), triangles=triangles, bounds=report['bounds'])))


if __name__ == '__main__':
    main()

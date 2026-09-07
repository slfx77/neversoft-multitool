"""Render selected saved-GLB placements for a close visual check in Blender.

Usage: blender -b --factory-startup --python this.py -- scene.glb detail.png 3,4,5,6
Only the in-memory view is filtered; the complete exported scene is unchanged.
"""
import json
import math
import re
import sys
from pathlib import Path

import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index('--') + 1:]
source, output = map(lambda v: Path(v).resolve(), args[:2])
selected = {int(value) for value in args[2].split(',')}
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=str(source))
kept = []
for obj in list(bpy.context.scene.objects):
    if obj.type != 'MESH': continue
    match = re.match(r'placement_(\d+)_', obj.name)
    if not match and obj.data: match = re.match(r'placement_(\d+)_', obj.data.name)
    if match and int(match[1]) in selected: kept.append(obj.name)
    else: bpy.data.objects.remove(obj, do_unlink=True)
assert kept
scene = bpy.context.scene
scene.render.engine = 'BLENDER_EEVEE'
scene.render.resolution_x = scene.render.resolution_y = 960
scene.render.image_settings.file_format = 'PNG'
scene.view_settings.view_transform = 'Standard'
scene.view_settings.look = 'None'
scene.world = bpy.data.worlds.new('inspection_world'); scene.world.use_nodes = True
scene.world.node_tree.nodes['Background'].inputs[0].default_value = (0.14, 0.15, 0.17, 1)
sun_data = bpy.data.lights.new('inspection_sun', 'SUN'); sun_data.energy = 3
sun = bpy.data.objects.new('inspection_sun', sun_data); scene.collection.objects.link(sun)
sun.rotation_euler = (0.9, 0, -0.4)
lo, hi = Vector((1e30,) * 3), Vector((-1e30,) * 3)
for obj in scene.objects:
    if obj.type != 'MESH': continue
    for corner in obj.bound_box:
        point = obj.matrix_world @ Vector(corner)
        for axis in range(3): lo[axis] = min(lo[axis], point[axis]); hi[axis] = max(hi[axis], point[axis])
centre = (lo + hi) / 2; extent = max(hi - lo)
camera_data = bpy.data.cameras.new('inspection_camera'); camera_data.lens = 50
camera_data.clip_start = extent * 1e-4; camera_data.clip_end = extent * 20
camera = bpy.data.objects.new('inspection_camera', camera_data); scene.collection.objects.link(camera)
az, el = math.radians(35), math.radians(30)
camera.location = centre + Vector((math.sin(az) * math.cos(el), -math.cos(az) * math.cos(el), math.sin(el))) * extent * 2.4
camera.rotation_euler = (centre - camera.location).normalized().to_track_quat('-Z', 'Y').to_euler()
scene.camera = camera
scene.render.filepath = str(output)
bpy.ops.render.render(write_still=True)
output.with_suffix('.json').write_text(json.dumps(dict(source=str(source), placements=kept,
    bounds=[list(lo), list(hi)], policy='Filtered inspection view; complete saved scene is unchanged.'), indent=2) + '\n')

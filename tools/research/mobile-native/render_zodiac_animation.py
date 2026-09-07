"""Blender preview of three saved static native-update poses, with no FPS.

blender -b --factory-startup --python this.py -- output/mobile-zodiac-animation-smoke
Only imports exported GLBs. Neutral viewer lighting is an explicit preview
policy, not a claim of native framebuffer reproduction.
"""
import json
from pathlib import Path
import sys

import bpy
from mathutils import Vector


def render(source, output):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(source))
    scene = bpy.context.scene
    points = [obj.matrix_world @ vertex.co for obj in scene.objects if obj.type == 'MESH'
              for vertex in obj.data.vertices]
    low = Vector(tuple(min(point[i] for point in points) for i in range(3)))
    high = Vector(tuple(max(point[i] for point in points) for i in range(3)))
    centre, extent = (low + high) / 2, max(high - low)
    camera_data = bpy.data.cameras.new('preview_camera')
    camera = bpy.data.objects.new('preview_camera', camera_data)
    scene.collection.objects.link(camera)
    camera.location = centre + Vector((1.2, -2.1, 0.9)) * extent
    camera.rotation_euler = (centre - camera.location).to_track_quat('-Z', 'Y').to_euler()
    camera_data.clip_start, camera_data.clip_end = extent * .001, extent * 20
    camera_data.lens = 52
    scene.camera = camera
    sun_data = bpy.data.lights.new('preview_sun', 'SUN')
    sun_data.energy = 2
    sun = bpy.data.objects.new('preview_sun', sun_data)
    scene.collection.objects.link(sun)
    sun.rotation_euler = (.6, -.3, -.6)
    scene.world = bpy.data.worlds.new('preview_world')
    scene.world.use_nodes = True
    scene.world.node_tree.nodes['Background'].inputs[0].default_value = (.16, .17, .19, 1)
    engines = {item.identifier for item in scene.render.bl_rna.properties['engine'].enum_items}
    scene.render.engine = 'BLENDER_EEVEE_NEXT' if 'BLENDER_EEVEE_NEXT' in engines else 'BLENDER_EEVEE'
    scene.view_settings.view_transform = 'Standard'
    scene.render.resolution_x = scene.render.resolution_y = 640
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = 'PNG'
    scene.render.filepath = str(output)
    bpy.ops.render.render(write_still=True)
    print('ZODIAC_NATIVE_UPDATE_PREVIEW', source, tuple(low), tuple(high), flush=True)


root = Path(sys.argv[sys.argv.index('--') + 1]).resolve()
for folder, sample_index, name in [('model_00_clip_146', 0, 'initial-rider'),
                                    ('model_00_clip_146', -1, 'initial-clip-endpoint'),
                                    ('rider_alternate_29', 0, 'alternate-outfit-29')]:
    manifest = json.loads((root / folder / 'zodiac-animation-manifest.json').read_text())
    sample = manifest['samples'][sample_index]
    render(root / folder / sample['outputName'], root / (name + '.png'))

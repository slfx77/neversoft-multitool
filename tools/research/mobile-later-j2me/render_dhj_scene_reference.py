"""Blender-only visual inspection of an independently reconstructed DHJ OBJ."""
import math
from pathlib import Path
import sys
import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index('--') + 1:]
source, output = Path(args[0]).resolve(), Path(args[1]).resolve()
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.wm.obj_import(filepath=str(source), forward_axis='NEGATIVE_Z', up_axis='Y')
low, high = Vector((1e30,) * 3), Vector((-1e30,) * 3)
for obj in bpy.context.scene.objects:
    if obj.type != 'MESH':
        continue
    for corner in obj.bound_box:
        point = obj.matrix_world @ Vector(corner)
        for axis in range(3):
            low[axis] = min(low[axis], point[axis]); high[axis] = max(high[axis], point[axis])
for material in bpy.data.materials:
    if material.use_nodes:
        for node in material.node_tree.nodes:
            if node.type == 'TEX_IMAGE':
                node.interpolation = 'Closest'
                node.extension = 'EXTEND'
scene = bpy.context.scene
scene.render.engine = 'BLENDER_EEVEE'
scene.view_settings.view_transform = 'Standard'
scene.render.resolution_x = 1280
scene.render.resolution_y = 720
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = 'PNG'
scene.world = bpy.data.worlds.new('world')
scene.world.use_nodes = True
scene.world.node_tree.nodes['Background'].inputs[0].default_value = (0.16, 0.18, 0.21, 1)
sun = bpy.data.objects.new('sun', bpy.data.lights.new('sun', 'SUN'))
bpy.context.collection.objects.link(sun)
sun.data.energy = 2.0
sun.rotation_euler = (0.5, -0.3, -0.5)
centre = (low + high) / 2
extent = max(high - low)
camera = bpy.data.objects.new('overview', bpy.data.cameras.new('overview'))
bpy.context.collection.objects.link(camera)
camera.data.lens = 42
camera.data.type = 'ORTHO'
camera.data.ortho_scale = extent * 1.55
camera.data.clip_start = max(extent * 1e-5, 0.01)
camera.data.clip_end = extent * 8
camera.location = centre + Vector((0.1, -1.4, 1.0)) * extent
camera.rotation_euler = (centre - camera.location).to_track_quat('-Z', 'Y').to_euler()
scene.camera = camera
output.parent.mkdir(parents=True, exist_ok=True)
scene.render.filepath = str(output)
bpy.ops.render.render(write_still=True)
print('DHJ_REFERENCE_RENDER ' + str(output))

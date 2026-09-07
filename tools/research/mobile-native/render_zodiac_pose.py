"""Blender preview of an actual Zodiac CLI GLB at an explicit exported tick.

Run Blender -b --factory-startup --python this.py -- input.glb output.png tick fps.
Uses the exported animation time policy and neutral viewer lighting; not a
native framebuffer reference. No original game code is executed.
"""
import math
from pathlib import Path
import sys

import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
source, output = Path(args[0]).resolve(), Path(args[1]).resolve()
tick, fps = (float(args[2]), float(args[3])) if len(args) >= 4 else (0, 37)
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=str(source))
scene = bpy.context.scene
first = min((action.frame_range[0] for action in bpy.data.actions), default=0)
frame = first + tick * scene.render.fps / scene.render.fps_base / fps
scene.frame_set(int(math.floor(frame)), subframe=frame % 1)
bpy.context.view_layer.update()
graph = bpy.context.evaluated_depsgraph_get()
points = []
for obj in scene.objects:
    if obj.type != "MESH":
        continue
    evaluated = obj.evaluated_get(graph)
    mesh = evaluated.to_mesh()
    points.extend(evaluated.matrix_world @ vertex.co for vertex in mesh.vertices)
    evaluated.to_mesh_clear()
lo = Vector(tuple(min(p[i] for p in points) for i in range(3)))
hi = Vector(tuple(max(p[i] for p in points) for i in range(3)))
centre, extent = (lo + hi) / 2, max(hi - lo)
camera_data = bpy.data.cameras.new("preview_camera")
camera = bpy.data.objects.new("preview_camera", camera_data)
scene.collection.objects.link(camera)
camera.location = centre + Vector((1.2, -2.1, 0.9)) * extent
camera.rotation_euler = (centre - camera.location).to_track_quat("-Z", "Y").to_euler()
camera_data.clip_start, camera_data.clip_end = extent * 0.001, extent * 20
camera_data.lens = 52
scene.camera = camera
sun_data = bpy.data.lights.new("preview_sun", type="SUN")
sun_data.energy = 2
sun = bpy.data.objects.new("preview_sun", sun_data)
scene.collection.objects.link(sun)
sun.rotation_euler = (0.6, -0.3, -0.6)
scene.world = bpy.data.worlds.new("preview_world")
scene.world.use_nodes = True
scene.world.node_tree.nodes["Background"].inputs[0].default_value = (0.16, 0.17, 0.19, 1)
scene.render.engine = "BLENDER_EEVEE"
scene.view_settings.view_transform = "Standard"
scene.render.resolution_x = scene.render.resolution_y = 800
scene.render.image_settings.file_format = "PNG"
output.parent.mkdir(parents=True, exist_ok=True)
scene.render.filepath = str(output)
bpy.ops.render.render(write_still=True)
print("ZODIAC_PREVIEW", source.name, "tick", tick, "export_fps", fps, "bounds", tuple(lo), tuple(hi))

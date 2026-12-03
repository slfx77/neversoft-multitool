# SPDX-License-Identifier: 0BSD
"""Run in Blender with --background --factory-startup --python-exit-code 1 --python."""

import math
from pathlib import Path
import runpy

import bpy
from mathutils import Quaternion, Vector


root = Path(__file__).resolve().parents[3]
set_park_view = runpy.run_path(str(root / "src/NeversoftMultitool/BlenderExporter/park_view.py"))["set_park_view"]
terrain = bpy.data.objects["Cube"]
terrain.location = (-4060, -1748, 683)
terrain.scale = (1673, 4379, 1374)

sky = bpy.data.collections.new("NeversoftSky")
bpy.context.scene.collection.children.link(sky)
shell = terrain.copy()
sky.objects.link(shell)
shell.scale *= 100
overlay = terrain.copy()
overlay.name = "collision_overlay_000"
bpy.context.collection.objects.link(overlay)
overlay.location.x += 20000

units = bpy.context.scene.unit_settings
original_units = (units.system, units.scale_length)
set_park_view([terrain, shell, overlay])
assert (units.system, units.scale_length) == original_units

set_park_view([terrain, shell, overlay], unit_scale=0.0254, interior_overview=True)
space = next(a.spaces.active for a in bpy.data.screens["Layout"].areas if a.type == 'VIEW_3D')
view = space.region_3d
assert space.shading.show_backface_culling
assert (view.view_location - terrain.location).length < 0.01
assert units.system == 'METRIC'
assert math.isclose(units.scale_length, 0.0254, rel_tol=1e-6)
for corner in terrain.bound_box:
    point = view.view_rotation.inverted() @ (terrain.matrix_world @ Vector(corner) - view.view_location)
    depth = view.view_distance - point.z
    assert space.clip_start < depth < space.clip_end
    assert abs(point.x) * space.lens / 36 < depth
    assert abs(point.y) * space.lens / 36 * 16 / 9 < depth

# An extent aligned with the viewing axis can satisfy both side planes while crossing the near plane.
terrain.location = (0, 0, 0)
terrain.scale = (0.001, 0.001, 10000)
view.view_rotation = Quaternion((1, 0, 0, 0))
set_park_view([terrain])
for corner in terrain.bound_box:
    point = view.view_rotation.inverted() @ (terrain.matrix_world @ Vector(corner) - view.view_location)
    depth = view.view_distance - point.z
    assert space.clip_start < depth < space.clip_end, (space.clip_start, depth, space.clip_end)

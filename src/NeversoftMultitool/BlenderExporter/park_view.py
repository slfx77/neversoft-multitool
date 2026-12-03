# SPDX-License-Identifier: 0BSD
"""Fit the opening editor view to a composed park's visible geometry."""

from itertools import product
from math import isfinite

import bpy
from mathutils import Vector


def _park_bounds(objects):
    low = [float("inf")] * 3
    high = [float("-inf")] * 3
    for obj in objects:
        if obj.name.startswith("collision_overlay") or any(c.name == "NeversoftSky" for c in obj.users_collection):
            continue
        for corner in obj.bound_box:
            point = obj.matrix_world @ Vector(corner)
            if not all(isfinite(v) for v in point):
                continue
            for axis, value in enumerate(point):
                low[axis] = min(low[axis], value)
                high[axis] = max(high[axis], value)
    if all(isfinite(v) for v in low):
        return Vector(low), Vector(high)
    return None


def set_park_view(objects, *, unit_scale=None, interior_overview=False):
    scene = bpy.context.scene
    if unit_scale is not None:
        scene.unit_settings.system = 'METRIC'
        scene.unit_settings.scale_length = unit_scale
    bpy.context.view_layer.update()
    bounds = _park_bounds(objects)
    if bounds is None:
        return
    low, high = bounds
    center = (low + high) * 0.5
    corners = [Vector(p) - center for p in product(*zip(low, high))]
    radius = max(v.length for v in corners)
    if radius == 0:
        return

    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type != 'VIEW_3D':
                continue
            space = area.spaces.active
            view = space.region_3d
            if view is None or view.view_perspective == 'CAMERA':
                continue
            region = next((r for r in area.regions if r.type == 'WINDOW'), None)
            aspect = region.width / region.height if region and region.width > 0 and region.height > 0 else 16 / 9
            # Blender scales the short viewport axis to preserve the lens on the long axis.
            # Allow both the saved editor aspect and a typical widescreen window after reopening.
            focal = space.lens / 36
            focal_x = focal * max(1, 1 / max(aspect, 0.01))
            focal_y = focal * max(aspect, 16 / 9)
            rotation = view.view_rotation.inverted()
            local = [rotation @ corner for corner in corners]
            space.clip_start = min(1.0, radius / 10000)
            # A corner close to the optical axis still needs room in front of the near plane.
            # Keep that clearance representable when Blender stores the distance as a float.
            near_clearance = max(2 * space.clip_start, radius * 1e-6)
            distance = max(p.z + max(near_clearance, 1.15 * abs(p.x) * focal_x, 1.15 * abs(p.y) * focal_y)
                           for p in local)
            view.view_location = center
            view.view_distance = max(distance, radius)
            view.view_perspective = 'PERSP'
            space.clip_end = max(space.clip_end, 4 * (view.view_distance + radius))
            if interior_overview:
                space.shading.show_backface_culling = True

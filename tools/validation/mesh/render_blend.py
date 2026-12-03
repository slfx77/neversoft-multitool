# Render one framed viewport image of a .blend's model at a given clip+frame,
# for before/after visual comparison of the PSX Blender export. Workbench engine
# with textured shading (the game materials are unlit emission) — fast, no light
# rig needed. Camera auto-frames the deformed bounds so before (huge) and after
# (metres) both fill the frame.
#
# Run: blender -b --factory-startup --python render_blend.py -- <blend> <clip_substr> <frame> <out.png> [--material-graph]
# Use --material-graph for prelit levels so the renderer evaluates the exported vertex colors and textures.
import argparse
import os
import sys

import bpy
from mathutils import Vector


def deformed_bounds():
    dg = bpy.context.evaluated_depsgraph_get()
    lo, hi = Vector((1e30,) * 3), Vector((-1e30,) * 3)
    for obj in bpy.context.scene.objects:
        if obj.type != "MESH":
            continue
        ev = obj.evaluated_get(dg)
        me = ev.to_mesh()
        mw = ev.matrix_world
        for v in me.vertices:
            w = mw @ v.co
            for i in range(3):
                lo[i] = min(lo[i], w[i]); hi[i] = max(hi[i], w[i])
        ev.to_mesh_clear()
    return lo, hi


def configure_preview(scene, material_graph):
    if material_graph:
        for engine in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
            try:
                scene.render.engine = engine
                break
            except TypeError:
                continue
        else:
            raise RuntimeError("Eevee is required to review the exported material graph.")
        scene.view_settings.view_transform = "Standard"
        scene.view_settings.look = "None"
        scene.view_settings.exposure = 0.0
        scene.view_settings.gamma = 1.0
        return

    scene.render.engine = "BLENDER_WORKBENCH"
    shading = scene.display.shading
    shading.light = "STUDIO"
    shading.color_type = "TEXTURE"
    shading.show_shadows = False


def main():
    parser = argparse.ArgumentParser(description="Render an exported Blender scene from a fitted review camera.")
    parser.add_argument("blend")
    parser.add_argument("clip_substring")
    parser.add_argument("frame", type=int)
    parser.add_argument("output")
    parser.add_argument("--material-graph", action="store_true",
                        help="Use Eevee to display the original vertex colors and evaluated material nodes.")
    arguments = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    bpy.ops.wm.open_mainfile(filepath=arguments.blend)
    scene = bpy.context.scene
    arm = next((o for o in scene.objects if o.type == "ARMATURE"), None)
    act = next((a for a in bpy.data.actions if arguments.clip_substring.lower() in a.name.lower()), None)
    if arm and act:
        ad = arm.animation_data or arm.animation_data_create()
        ad.action = act
        try:
            if hasattr(act, "slots") and len(act.slots):
                ad.action_slot = act.slots[0]
        except Exception:
            pass
    scene.frame_set(arguments.frame)

    lo, hi = deformed_bounds()
    center = (lo + hi) / 2.0
    size = max(max(hi - lo), 1e-4)

    cam_data = bpy.data.cameras.new("Cam")
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    scene.camera = cam
    d = size * 1.7
    cam.location = center + Vector((d * 0.35, -d, d * 0.25))
    cam.rotation_euler = (center - cam.location).to_track_quat("-Z", "Y").to_euler()
    cam_data.clip_start = max(size / 1000.0, 1e-4)
    cam_data.clip_end = d * 20.0

    configure_preview(scene, arguments.material_graph)
    scene.render.resolution_x = 760
    scene.render.resolution_y = 900
    scene.render.filepath = arguments.output
    bpy.ops.render.render(write_still=True)
    print(f"RENDERED {os.path.basename(arguments.output)} size={size:.2f} center=({center.x:.2f},{center.y:.2f},{center.z:.2f})")


main()

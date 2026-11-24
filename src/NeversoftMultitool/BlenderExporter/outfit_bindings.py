# SPDX-License-Identifier: 0BSD
"""Bind outfit geometry to the actor's editable pose using the outfit's original inverse binds."""

import math

import bpy


def make_outfit_bindings(manifest, armatures, flat_matrix):
    palettes = {}
    bindings = {}
    for mesh in manifest.get("Meshes", []):
        for primitive in mesh.get("Primitives", []):
            skin = primitive.get("Skin")
            if not skin or skin.get("InverseBindMatrices") is None:
                continue
            index = skin["SkeletonIndex"]
            if not 0 <= index < len(armatures):
                raise ValueError(f"Outfit skin references missing skeleton {index}.")
            armature, names = armatures[index]
            palette = tuple(tuple(values) for values in skin["InverseBindMatrices"])
            if (armature is None or len(palette) != len(names) or
                    any(len(values) != 16 or not all(map(math.isfinite, values)) for values in palette)):
                raise ValueError(f"Invalid outfit inverse binds for skeleton {index}.")
            key = (index, palette)
            if key not in palettes:
                palettes[key] = _add_deform_bones(armature, names, palette, flat_matrix)
            bindings[id(primitive)] = palettes[key]
    return bindings


def _add_deform_bones(armature, target_names, palette, flat_matrix):
    # Blender normally derives inverse binds from the edit bones. An identity-rest
    # deform bone with Child Of instead evaluates pose(target) @ supplied_inverse.
    # The ordinary armature modifier then weights each joint's contribution once.
    collection = armature.data.collections.get("Outfit bindings")
    if collection is None:
        collection = armature.data.collections.new("Outfit bindings")
    bpy.context.view_layer.objects.active = armature
    bpy.ops.object.mode_set(mode='EDIT')
    names = []
    try:
        for target in target_names:
            bone = armature.data.edit_bones.new(f"outfit_bind_{target}")
            bone.head = (0, 0, 0)
            bone.tail = (0, 0.05, 0)
            for current in list(bone.collections):
                current.unassign(bone)
            collection.assign(bone)
            names.append(bone.name)
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')
    collection.is_visible = False
    for name, target, values in zip(names, target_names, palette):
        constraint = armature.pose.bones[name].constraints.new('CHILD_OF')
        constraint.target = armature
        constraint.subtarget = target
        # Child Of converts the target back to the owner's pose space. Its
        # world target includes the armature transform needed by that conversion.
        constraint.target_space = 'WORLD'
        constraint.owner_space = 'POSE'
        constraint.inverse_matrix = flat_matrix(values)
        constraint.set_inverse_pending = False
    return names

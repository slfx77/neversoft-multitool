# SPDX-License-Identifier: 0BSD
"""Editable American Sk8land selection poses from the original joint matrices."""
import itertools
from pathlib import Path
import sys

import bpy
from mathutils import Matrix, Quaternion
import numpy as np


def _normal_transport():
    # The project reference publishes this Shared helper and its blender_import package beside the app.
    directory = Path(__file__).resolve().parents[1] / "blender"
    sys.path.insert(0, str(directory))
    try:
        import skin_normals
        return skin_normals
    finally:
        sys.path.pop(0)


def _factors(linear):
    """Two proper rotations around a signed diagonal scale, in Blender column-vector order."""
    u, values, vt = np.linalg.svd(linear)
    if np.linalg.det(u) < 0:
        u[:, -1] *= -1
        values[-1] *= -1
    axes = vt.T.copy()
    if np.linalg.det(axes) < 0:
        axes[:, -1] *= -1
        values[-1] *= -1
    return u, values, axes


_PERMUTATIONS = [(order, np.array(sign)) for order in itertools.permutations(range(3))
                 for sign in itertools.product((-1, 1), repeat=3)
                 if np.linalg.det(np.eye(3)[:, order] * sign) > 0]


def _align(left, scale, right, previous):
    # A signed permutation of eigenvectors represents precisely the same stretch. Pick the nearest
    # representation so inspecting the corrective tracks never shows arbitrary sign/sort exchanges.
    order, sign = max(_PERMUTATIONS, key=lambda item:
                      float(np.sum(previous * (right[:, item[0]] * item[1]))))
    return left[:, order] * sign, scale[list(order)], right[:, order] * sign


def _float_buffer(read, path, count):
    data = read(path)
    if data is None or len(data) != 4 * count:
        raise ValueError(f"Incomplete DS selection buffer {path}")
    values = np.frombuffer(data, dtype="<f4")
    if not np.isfinite(values).all():
        raise ValueError(f"Nonfinite DS selection data in {path}")
    return values


def _edit_matrix(matrix):
    rigid = np.eye(4)
    left, _, right = _factors(matrix[:3, :3])
    rigid[:3, :3] = left @ right.T
    rigid[:3, 3] = matrix[:3, 3]
    return rigid


def _curves(target, bone, property_name, frames, keys, hidden=False):
    keys = np.array(keys, dtype=np.float32)
    for component in range(keys.shape[1]):
        curve = target.fcurves.new(data_path=bone.path_from_id(property_name), index=component)
        curve.keyframe_points.add(len(frames))
        curve.keyframe_points.foreach_set("co", np.column_stack((frames, keys[:, component])).ravel())
        for point in curve.keyframe_points:
            point.interpolation = 'CONSTANT'
        curve.hide = hidden
        curve.update()


def _quaternion(matrix, previous):
    value = Matrix(matrix).to_quaternion().normalized()
    if previous is not None and value.dot(Quaternion(previous)) < 0:
        value.negate()
    return tuple(value)


class SelectionRig:
    """Keep the source control's polar rotation editable; two hidden child bones carry exact affine stretch."""

    def __init__(self, manifest, read):
        clips = manifest.get("Animations", [])
        if len(clips) != 1 or manifest.get("SourceKind") != 'NdsModel':
            raise ValueError("The DS selection must be one combined player action.")
        self.name = clips[0]["Name"]
        self.actor_name = manifest["Name"]
        self.read = read
        self.normal_transport = _normal_transport()
        self.normal_joints = {}
        self.static_normal_parts = set()
        self.parts = {}
        self.frames = None
        for entry in clips[0]["NdsSelectionSamples"]:
            owner = entry["SkeletonIndex"]
            bones = manifest["Skeletons"][owner]["Bones"]
            count = entry["FrameCount"]
            if owner in self.parts or entry["JointCount"] != len(bones) or count < 1:
                raise ValueError("The DS selection palette does not match its rig.")
            static_normals = entry.get("StaticGxNormals", False)
            if not isinstance(static_normals, bool):
                raise ValueError("StaticGxNormals must be a boolean.")
            if static_normals:
                self.static_normal_parts.add(owner)
            times = _float_buffer(read, entry["TimesBuffer"], count)
            # NMT's explicit presentation cadence is 30 Hz. Save integer frames for editing and stepping.
            frames = np.rint(times * 30).astype(np.float32)
            if (not np.array_equal(frames, np.arange(count)) or np.max(np.abs(frames - times * 30)) > 1e-4
                    or self.frames is not None and not np.array_equal(self.frames, frames)):
                raise ValueError("The DS body and board require the same discrete selection timeline.")
            self.frames = frames
            matrices = _float_buffer(read, entry["MatrixBuffer"], count * len(bones) * 16)
            matrices = matrices.reshape(len(bones), count, 4, 4).transpose(0, 1, 3, 2)
            if not np.all(matrices[:, :, 3] == [0, 0, 0, 1]):
                raise ValueError("The DS selection contains a non-affine sample.")
            inverses = []
            for bone in bones:
                if bone["ParentIndex"] != -1:
                    raise ValueError("DS selection palettes require flat source joints.")
                bind = np.array(bone["LocalTransform"], dtype=np.float64).reshape(4, 4).T
                inverse = np.array(bone["InverseBindMatrix"], dtype=np.float64).reshape(4, 4).T
                if not np.allclose(bind @ inverse, np.eye(4), atol=1e-5, rtol=0):
                    raise ValueError("DS selection joint has an inconsistent inverse bind.")
                inverses.append(inverse)
                # Edit bones carry only position and orientation. The corrective bones supply the source
                # inverse bind after the actual rigid edit bones are created.
                bone["LocalTransform"] = _edit_matrix(bind).T.flatten().tolist()
            self.parts[owner] = (matrices, inverses)
        if set(self.parts) != set(range(len(manifest["Skeletons"]))):
            raise ValueError("The DS selection cannot omit a rig.")

    def prepare_normals(self, mesh, primitive, normals):
        def words(key):
            data = self.read(primitive.get(key))
            if data is None or len(data) != 4 * len(mesh.vertices):
                raise ValueError("Invalid DS " + key + " for " + mesh.name)
            return np.frombuffer(data, dtype="<i4")

        raw = mesh.attributes.new("nds_gx_normal", 'INT', 'POINT')
        raw.data.foreach_set("value", words("NdsNormalBuffer"))
        corners = np.empty(len(mesh.loops), dtype="<i4")
        mesh.loops.foreach_get("vertex_index", corners)
        source = mesh.attributes.new(self.normal_transport.SOURCE_ATTRIBUTE, 'FLOAT_VECTOR', 'CORNER')
        source.data.foreach_set("vector", np.array(normals, dtype="<f4")[corners].ravel())
        owner = (primitive.get("Skin") or {}).get("SkeletonIndex")
        if owner in self.static_normal_parts:
            self.normal_joints[mesh.name] = np.zeros((len(corners), 1), dtype="<i4")
        else:
            # A NORMAL remains latched even if the position joint changes before the following VTX.
            self.normal_joints[mesh.name] = words("NdsNormalJointsBuffer")[corners, None]
        for face in mesh.polygons:
            face.use_smooth = True
        mesh.normals_split_custom_set_from_vertices(normals)

    def _group_objects(self, armatures, meshes):
        # Both the rig and skater mesh already have the same game-to-Blender transform. Put it on one
        # actor parent so position skinning and Shared's normal transport use the same object space.
        bpy.context.view_layer.update()
        rigs = [arm for arm, _ in armatures]
        transform = rigs[0].matrix_world.copy()
        children = [*rigs, *meshes]
        if any(not np.allclose(child.matrix_world, transform, atol=1e-6, rtol=0) for child in children):
            raise ValueError("DS selection geometry and rigs have different placements.")
        actor = bpy.data.objects.new(self.actor_name, None)
        bpy.context.collection.objects.link(actor)
        actor.matrix_world = transform
        for child in children:
            child.parent = actor
            child.matrix_parent_inverse = Matrix.Identity(4)
            child.matrix_basis = Matrix.Identity(4)
        bpy.context.view_layer.update()

    def animate(self, armatures, objects, make_target, stash, configure_timeline):
        self._group_objects(armatures, objects)
        action = bpy.data.actions.new(name=self.name)
        target = make_target(action)
        bpy.context.scene.render.fps = 30
        bpy.context.scene.render.fps_base = 1
        for owner, (matrices, inverses) in self.parts.items():
            arm, names = armatures[owner]
            helpers, static_normal_bone = self._make_helpers(arm, names, owner in self.static_normal_parts)
            self._bind_deform_bones(objects, arm, names, helpers)
            for i, name in enumerate(names):
                self._animate_joint(arm, target, name, helpers[i], matrices[i], inverses[i])
            stash(arm.animation_data_create(), [action])
            normal_bones = [static_normal_bone] if static_normal_bone is not None else [pair[1] for pair in helpers]
            for obj in objects:
                if obj.find_armature() == arm:
                    joints = self.normal_joints[obj.data.name]
                    self.normal_transport.install(obj, arm, normal_bones, joints, np.ones(joints.shape, dtype="<f4"))
        configure_timeline({action}, {action})

    @staticmethod
    def _make_helpers(arm, names, static_normals):
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.mode_set(mode='EDIT')
        helpers = []
        static_normal_bone = None
        try:
            edit = arm.data.edit_bones
            for name in names:
                control = edit[name]
                control.use_deform = False
                pair = []
                parent = control
                for suffix in ("_stretch_axes", "_deform"):
                    helper = edit.new(name + suffix)
                    helper.head, helper.tail, helper.roll = control.head.copy(), control.tail.copy(), control.roll
                    helper.parent = parent
                    helper.use_deform = suffix == "_deform"
                    pair.append(helper.name)
                    parent = helper
                helpers.append(pair)
            if static_normals:
                # Keep the authored direction in the actor's space through an unkeyed rest bone.
                helper = edit.new("nds_gx_static_normal")
                helper.head, helper.tail, helper.roll = (0, 0, 0), (0, 1, 0), 0
                helper.use_deform = True
                static_normal_bone = helper.name
        finally:
            bpy.ops.object.mode_set(mode='OBJECT')
        # The two compensating arms share their parent's edit frame. Only the original controls are shown.
        for pair in helpers:
            for name in pair:
                arm.data.bones[name].hide = True
        if static_normal_bone is not None:
            arm.data.bones[static_normal_bone].hide = True
        return helpers, static_normal_bone

    @staticmethod
    def _bind_deform_bones(objects, arm, names, helpers):
        for obj in objects:
            if obj.find_armature() != arm:
                continue
            by_group = {group.index: names.index(group.name) for group in obj.vertex_groups}
            for vertex in obj.data.vertices:
                active = [g for g in vertex.groups if g.weight != 0]
                if len(active) != 1 or active[0].weight != 1:
                    raise ValueError("DS selection geometry must have one exact joint influence per vertex.")
            for group in obj.vertex_groups:
                group.name = helpers[by_group[group.index]][1]

    def _animate_joint(self, arm, target, name, helpers, matrices, inverse_bind):
        control = arm.pose.bones[name]
        basis, deform = [arm.pose.bones[n] for n in helpers]
        for bone in (control, basis, deform):
            bone.rotation_mode = 'QUATERNION'
        edit = np.array(control.bone.matrix_local, dtype=np.float64)
        inverse_edit = np.linalg.inv(edit)
        locations, rotations, offsets, stretch_axes, stretch, undo_axes = [], [], [], [], [], []
        previous = np.eye(3)
        for source in matrices:
            # Blender applies finalPose @ inverse(editRest) to the original rest vertex and normal.
            # Choose finalPose = originalPose @ sourceInverseBind @ editRest. Under its visible
            # translation/rotation control, two ordinary child TRS bones encode the remaining affine.
            rigid = _edit_matrix(source.astype(np.float64))
            control_basis = inverse_edit @ rigid
            correction = np.linalg.solve(rigid, source @ inverse_bind @ edit)
            left, scale, right = _factors(correction[:3, :3])
            left, scale, right = _align(left, scale, right, previous)
            previous = right
            locations.append(control_basis[:3, 3])
            rotations.append(_quaternion(control_basis[:3, :3], rotations[-1] if rotations else None))
            offsets.append(correction[:3, 3])
            stretch_axes.append(_quaternion(left, stretch_axes[-1] if stretch_axes else None))
            stretch.append(scale)
            undo_axes.append(_quaternion(right.T, undo_axes[-1] if undo_axes else None))
        _curves(target, control, "location", self.frames, locations)
        _curves(target, control, "rotation_quaternion", self.frames, rotations)
        _curves(target, basis, "location", self.frames, offsets, True)
        _curves(target, basis, "rotation_quaternion", self.frames, stretch_axes, True)
        _curves(target, basis, "scale", self.frames, stretch, True)
        _curves(target, deform, "rotation_quaternion", self.frames, undo_axes, True)

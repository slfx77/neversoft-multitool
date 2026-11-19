#!/usr/bin/env python3
"""Exercise the shipped ordinary Blender importer, without a managed build.

Run: blender --background --factory-startup --python-exit-code 1 --python
     tools/validation/mesh/test_blend_animation_channels.py
Only a small temporary package/output is written; no sample assets are needed.
"""

import copy
import importlib.util
import json
import math
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

import bpy


ROOT = Path(__file__).resolve().parents[3]
SCRIPT = ROOT / "src/NeversoftMultitool/BlenderExporter/import_package.py"
sys.dont_write_bytecode = True
SPEC = importlib.util.spec_from_file_location("nmt_blend_importer", SCRIPT)
IMPORTER = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(IMPORTER)


class BlendAnimationChannelTests(unittest.TestCase):
    def setUp(self):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        self.temporary = tempfile.TemporaryDirectory(prefix="nmt-blend-channels-")
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.output = self.directory / "animation.blend"
        self.manifest_path = self.directory / "manifest.json"
        # A translated rigid rest ensures ordinary channels actually traverse
        # pose-basis conversion, rather than only testing identity-rest data.
        self.manifest = {
            "BlendPath": str(self.output), "SourceKind": "Ps2Scene",
            "Skeletons": [{"Name": "rig", "Bones": [{
                "Name": "root", "ParentIndex": -1,
                "LocalTransform": [1, 0, 0, 0, 0, 1, 0, 0,
                                   0, 0, 1, 0, 2, 0, 0, 1],
            }]}],
            "Animations": [{"Name": "motion", "Channels": []}],
        }
        self.channel = self.add_channel("Translation", [2, 0, 0, 4, 0, 0])

    def write_floats(self, name, values):
        (self.directory / name).write_bytes(struct.pack("<" + "f" * len(values), *values))

    def add_channel(self, property_name, values, interpolation="Linear"):
        index = len(self.manifest["Animations"][0]["Channels"])
        times_path, values_path = f"times{index}.bin", f"values{index}.bin"
        self.write_floats(times_path, [0, 1])
        self.write_floats(values_path, values)
        channel = {
            "SkeletonIndex": 0, "BoneIndex": 0, "Property": property_name,
            "KeyCount": 2, "ValueStride": 4 if property_name == "Rotation" else 3,
            "TimesBuffer": times_path, "ValuesBuffer": values_path,
            "Interpolation": interpolation,
        }
        self.manifest["Animations"][0]["Channels"].append(channel)
        return channel

    def import_package(self):
        self.manifest_path.write_text(json.dumps(self.manifest), encoding="utf-8")
        # Use main(), its real file package loader and save operation. Only the
        # process argv is supplied here, exactly as the normal helper receives it.
        with patch.object(sys, "argv", [str(SCRIPT), "--", str(self.manifest_path)]):
            IMPORTER.main()

    def assert_refused(self, message, channel_index=0):
        previous = b"previous destination must survive"
        self.output.write_bytes(previous)
        with self.assertRaisesRegex(RuntimeError, f"Animation 'motion', channel {channel_index}:.*{message}"):
            self.import_package()
        self.assertEqual(previous, self.output.read_bytes())

    def check_interpolation(self, interpolation, expected_mid, expected_mode):
        self.channel["Interpolation"] = interpolation
        half = math.sqrt(0.5)
        self.add_channel("Rotation", [0, 0, 0, 1, 0, 0, half, half], interpolation)
        self.add_channel("Scale", [1, 1, 1, 2, 2, 2], interpolation)
        self.import_package()
        self.assertGreater(self.output.stat().st_size, 0)
        bpy.ops.wm.open_mainfile(filepath=str(self.output))
        armature = next(obj for obj in bpy.context.scene.objects if obj.type == "ARMATURE")
        action = armature.animation_data.action
        self.assertIsNotNone(action)
        curves = IMPORTER._get_action_fcurve_container(action).fcurves
        self.assertEqual(10, len(curves))
        by_path = {(curve.data_path, curve.array_index): curve for curve in curves}
        for curve in curves:
            self.assertEqual([expected_mode, expected_mode], [key.interpolation for key in curve.keyframe_points])
        bone_name = self.manifest["Skeletons"][0]["Bones"][0]["Name"]
        bone_path = f'pose.bones["{bpy.utils.escape_identifier(bone_name)}"]'
        location = by_path[(bone_path + '.location', 0)]
        scale = by_path[(bone_path + '.scale', 0)]
        rotation = by_path[(bone_path + '.rotation_quaternion', 3)]
        self.assertAlmostEqual(0, location.evaluate(0), places=5)
        self.assertAlmostEqual(2, location.evaluate(24), places=5)
        self.assertAlmostEqual(2 * expected_mid, location.evaluate(12), places=5)
        self.assertAlmostEqual(1 + expected_mid, scale.evaluate(12), places=5)
        self.assertAlmostEqual(half * expected_mid, rotation.evaluate(12), places=5)
        bpy.context.scene.frame_set(12)
        self.assertAlmostEqual(2 * expected_mid, armature.pose.bones[bone_name].location.x, places=5)

    def test_step_survives_save_reopen_and_holds_between_keys(self):
        self.check_interpolation("Step", 0, "CONSTANT")

    def test_linear_survives_save_reopen_and_interpolates_between_keys(self):
        self.check_interpolation("Linear", 0.5, "LINEAR")

    def test_quoted_and_backslash_bone_name_animates_real_pose(self):
        self.manifest["Skeletons"][0]["Bones"][0]["Name"] = 'root"\\joint'
        self.check_interpolation("Linear", 0.5, "LINEAR")

    def reopen_import(self):
        self.import_package()
        bpy.ops.wm.open_mainfile(filepath=str(self.output))

    def assert_timeline(self, first, last):
        scene = bpy.context.scene
        self.assertEqual(math.floor(first), scene.frame_start)
        self.assertEqual(math.ceil(last), scene.frame_end)
        self.assertAlmostEqual(first, scene.frame_current_final, places=5)

    def assert_strip_range(self, animation_data, action):
        tracks = [track for track in animation_data.nla_tracks
                  if len(track.strips) == 1 and track.strips[0].action == action]
        self.assertEqual(1, len(tracks))
        track = tracks[0]
        self.assertTrue(track.mute)
        strip = track.strips[0]
        first, last = action.frame_range
        self.assertAlmostEqual(first, strip.frame_start, places=5)
        self.assertAlmostEqual(last, strip.frame_end, places=5)
        self.assertAlmostEqual(first, strip.action_frame_start, places=5)
        self.assertAlmostEqual(last, strip.action_frame_end, places=5)
        self.assertAlmostEqual(1, strip.scale, places=6)
        self.assertEqual(action.slots[0], strip.action_slot)
        return track

    def test_ordinary_clip_opens_at_zero_with_outward_rounded_end(self):
        self.write_floats(self.channel["TimesBuffer"], [0, 25.6 / 24])
        self.reopen_import()
        self.assert_timeline(0, 25.6)
        armature = next(obj for obj in bpy.context.scene.objects if obj.type == "ARMATURE")
        action = armature.animation_data.action
        self.assertAlmostEqual(25.6, action.frame_range[1], places=4)
        self.assert_strip_range(armature.animation_data, action)

    def test_fractional_alternates_keep_authored_nla_time_and_union_extent(self):
        self.write_floats(self.channel["TimesBuffer"], [0.125, 1.0625])  # 3 .. 25.5 frames
        alternate = copy.deepcopy(self.channel)
        alternate.update(TimesBuffer="alternate-times.bin", ValuesBuffer="alternate-values.bin")
        self.write_floats(alternate["TimesBuffer"], [-0.03125, 2.015625])  # -0.75 .. 48.375
        self.write_floats(alternate["ValuesBuffer"], [2, 0, 0, 10, 0, 0])
        self.manifest["Animations"].append({"Name": "alternate", "Channels": [alternate]})
        # An unrelated datablock must not expand the imported clips' timeline.
        unrelated = bpy.data.actions.new(name="unrelated")
        unrelated.use_fake_user = True
        curve = IMPORTER._get_action_fcurve_container(unrelated).fcurves.new(data_path="location", index=0)
        curve.keyframe_points.insert(-200, 0)
        curve.keyframe_points.insert(300, 1)
        self.reopen_import()
        # Blender's playback range starts at zero; negative authored keys and
        # their NLA placement remain available without being shifted.
        self.assert_timeline(0, 48.375)
        self.assertIn("unrelated", bpy.data.actions)
        armature = next(obj for obj in bpy.context.scene.objects if obj.type == "ARMATURE")
        animation_data = armature.animation_data
        self.assertEqual("motion", animation_data.action.name)
        self.assertEqual(2, len(animation_data.nla_tracks))
        for name, expected_range in (("motion", (3, 25.5)), ("alternate", (-0.75, 48.375))):
            action = bpy.data.actions[name]
            self.assertEqual(expected_range, tuple(action.frame_range))
            track = self.assert_strip_range(animation_data, action)
            first, last = expected_range
            frames = [first, first + (last - first) * 0.25, (first + last) / 2, last]
            animation_data.action = action
            IMPORTER._bind_action_slot(animation_data, action)
            expected = []
            for frame in frames:
                bpy.context.scene.frame_set(math.floor(frame), subframe=frame - math.floor(frame))
                expected.append(armature.pose.bones["root"].location.x)
            self.assertGreater(expected[-1], expected[0])
            animation_data.action = None
            track.mute = False
            for frame, value in zip(frames, expected):
                bpy.context.scene.frame_set(math.floor(frame), subframe=frame - math.floor(frame))
                self.assertAlmostEqual(value, armature.pose.bones["root"].location.x, places=5)
            track.mute = True

    def test_morph_only_clip_sets_timeline_and_preserves_fractional_strip_origin(self):
        self.manifest["Skeletons"] = []
        self.manifest["Nodes"] = [{"Name": "face", "MeshIndex": 0}]
        positions = [(0, 0, 0), (1, 0, 0), (0, 1, 0)]
        vertices = b"".join(struct.pack("<12f", *position, 0, 0, 1, 1, 1, 1, 1, 0, 0)
                            for position in positions)
        (self.directory / "vertices.bin").write_bytes(vertices)
        (self.directory / "indices.bin").write_bytes(struct.pack("<3i", 0, 1, 2))
        self.write_floats("deltas.bin", [0, 0, 1] * 3)
        self.write_floats("morph-times.bin", [0.0625, 1.1875])  # 1.5 .. 28.5 frames
        self.write_floats("weights.bin", [0, 1])
        self.manifest["Meshes"] = [{"Name": "face", "Primitives": [{
            "VertexCount": 3, "VertexBuffer": "vertices.bin", "IndexBuffer": "indices.bin",
            "MorphTargets": [{"Name": "smile", "PositionDeltaBuffer": "deltas.bin"}],
        }]}]
        self.manifest["Animations"] = [{"Name": "expression", "Channels": [], "MorphChannel": {
            "MeshIndex": 0, "TargetCount": 1, "KeyCount": 2,
            "TimesBuffer": "morph-times.bin", "WeightsBuffer": "weights.bin",
        }}]
        self.reopen_import()
        self.assert_timeline(1.5, 28.5)
        mesh = next(obj for obj in bpy.context.scene.objects if obj.type == "MESH")
        keys = mesh.data.shape_keys
        action = keys.animation_data.action
        self.assertEqual((1.5, 28.5), tuple(action.frame_range))
        self.assert_strip_range(keys.animation_data, action)
        bpy.context.scene.frame_set(15)
        self.assertAlmostEqual(0.5, keys.key_blocks["smile"].value, places=6)

    def test_static_import_retains_default_scene_timeline(self):
        self.manifest["Animations"] = []
        self.reopen_import()
        scene = bpy.context.scene
        self.assertEqual((1, 250, 1, 0),
                         (scene.frame_start, scene.frame_end, scene.frame_current, scene.frame_subframe))

    def test_nonobject_channel_is_refused_with_action_and_channel_context(self):
        for value in (None, [], "channel", 1):
            with self.subTest(value=value):
                self.manifest["Animations"][0]["Channels"] = [value]
                self.assert_refused("channel must be an object")

    def test_nonstring_buffer_path_is_refused_with_context(self):
        for field in ("TimesBuffer", "ValuesBuffer"):
            original = self.channel[field]
            for value in (None, [], {}, 1):
                with self.subTest(field=field, value=value):
                    self.channel[field] = value
                    self.assert_refused(field + " must be a string path")
            self.channel[field] = original

    def test_missing_owners_are_not_silently_omitted(self):
        for field in ("SkeletonIndex", "BoneIndex"):
            for value in (-1, 1, 0.5, True):
                with self.subTest(field=field, value=value):
                    self.channel[field] = value
                    self.assert_refused("owner does not exist")
            self.channel[field] = 0

    def test_empty_skeleton_cannot_own_a_channel(self):
        self.manifest["Skeletons"][0]["Bones"] = []
        self.assert_refused("bone owner does not exist")

    def test_empty_or_nonintegral_key_count_is_refused(self):
        for value in (0, -1, 1.5, True):
            with self.subTest(value=value):
                self.channel["KeyCount"] = value
                self.assert_refused("key count")

    def test_wrong_property_or_stride_is_refused(self):
        for field, value in (("Property", "Unknown"), ("Property", "Rotation"),
                             ("ValueStride", 0), ("ValueStride", 4), ("ValueStride", 3.0)):
            with self.subTest(field=field, value=value):
                original = self.channel[field]
                self.channel[field] = value
                self.assert_refused("property and value stride")
                self.channel[field] = original

    def test_unsupported_interpolation_is_not_changed_to_linear(self):
        for value in ("CubicSpline", "Unknown", None):
            with self.subTest(value=value):
                self.channel["Interpolation"] = value
                self.assert_refused("only Step and Linear")
        del self.channel["Interpolation"]
        self.assert_refused("only Step and Linear")

    def test_missing_short_and_overlong_buffers_are_refused(self):
        for field in ("TimesBuffer", "ValuesBuffer"):
            path = self.directory / self.channel[field]
            original = path.read_bytes()
            for payload in (None, b"", original[:-1], original + b"\0\0\0\0"):
                with self.subTest(field=field, length=None if payload is None else len(payload)):
                    if payload is None:
                        path.unlink()
                    else:
                        path.write_bytes(payload)
                    self.assert_refused("must contain exactly")
            path.write_bytes(original)

    def test_nonfinite_or_nonincreasing_times_are_refused(self):
        for times in ([0, float("nan")], [0, float("inf")], [1, 0], [0, 0]):
            with self.subTest(times=times):
                self.write_floats(self.channel["TimesBuffer"], times)
                self.assert_refused("key times")

    def test_nonfinite_values_are_refused(self):
        for value in (float("nan"), float("inf"), -float("inf")):
            with self.subTest(value=value):
                self.write_floats(self.channel["ValuesBuffer"], [2, 0, 0, value, 0, 0])
                self.assert_refused("channel values")

    def test_later_malformed_channel_fails_instead_of_saving_partial_action(self):
        invalid = copy.deepcopy(self.channel)
        invalid["BoneIndex"] = 1
        self.manifest["Animations"][0]["Channels"].append(invalid)
        self.assert_refused("bone owner", channel_index=1)


if __name__ == "__main__":
    result = unittest.main(argv=[sys.argv[0]], exit=False)
    if not result.result.wasSuccessful():
        raise RuntimeError("Blender animation channel regression failed")

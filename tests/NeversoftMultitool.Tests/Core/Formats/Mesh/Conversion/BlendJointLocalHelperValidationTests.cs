using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendJointLocalHelperValidationTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const string InspectionScript = """
                                            import copy
                                            import importlib.util
                                            import io
                                            import json
                                            import math
                                            import struct
                                            import sys
                                            import zipfile
                                            import bpy
                                            from mathutils import Matrix

                                            importer_path, package_path, report_path = sys.argv[sys.argv.index('--') + 1:]
                                            spec = importlib.util.spec_from_file_location('joint_local_importer_under_test', importer_path)
                                            helper = importlib.util.module_from_spec(spec)
                                            spec.loader.exec_module(helper)
                                            with zipfile.ZipFile(package_path) as package:
                                                original_buffers = {name: package.read(name) for name in package.namelist()}
                                            original = json.loads(original_buffers['manifest.json'])
                                            assert original['SourceKind'] == 'Generic'
                                            assert original['Skeletons'][0]['BindMode'] == 'FlatJointLocalIdentityInverseBindV1'
                                            identity = [1.0 if i % 5 == 0 else 0.0 for i in range(16)]
                                            rejected = []
                                            scene_counts = (len(bpy.data.objects), len(bpy.data.armatures), len(bpy.data.actions))

                                            def packed(buffers):
                                                storage = io.BytesIO()
                                                with zipfile.ZipFile(storage, 'w') as package:
                                                    for name, value in buffers.items():
                                                        package.writestr(name, value)
                                                return zipfile.ZipFile(io.BytesIO(storage.getvalue()))

                                            def validate(manifest, buffers):
                                                with packed(buffers) as package:
                                                    return helper._validated_joint_local_bindings(manifest, package, None)

                                            def bone(manifest):
                                                return manifest['Skeletons'][0]['Bones'][0]

                                            def primitive(manifest):
                                                return manifest['Meshes'][0]['Primitives'][0]

                                            def channel(manifest, prop='Translation'):
                                                return next(item for item in manifest['Animations'][0]['Channels'] if item['Property'] == prop)

                                            def put_float(buffers, path, index, value):
                                                data = bytearray(buffers[path])
                                                struct.pack_into('<f', data, index * 4, value)
                                                buffers[path] = bytes(data)

                                            def put_skin(manifest, buffers, joints, weights):
                                                path = primitive(manifest)['Skin']['InfluenceBuffer']
                                                buffers[path] = struct.pack('<4i4f', *joints, *weights) + buffers[path][32:]

                                            def expect_reject(name, change):
                                                manifest, buffers = copy.deepcopy(original), original_buffers.copy()
                                                change(manifest, buffers)
                                                try:
                                                    validate(manifest, buffers)
                                                except RuntimeError as error:
                                                    assert 'Joint-local identity-bind' in str(error), (name, str(error))
                                                    rejected.append(name)
                                                else:
                                                    raise AssertionError(name + ' was accepted')

                                            assert len(validate(original, original_buffers)[0]) == 1
                                            expect_reject('unknown_mode', lambda m,b: m['Skeletons'][0].update(BindMode='future_unknown'))
                                            expect_reject('empty_rig', lambda m,b: m['Skeletons'][0].update(Bones=[]))
                                            expect_reject('missing_root', lambda m,b: m['Skeletons'][0].pop('RootTransform'))
                                            expect_reject('nonidentity_root', lambda m,b: m['Skeletons'][0]['RootTransform'].__setitem__(12, 1.0))
                                            expect_reject('parent', lambda m,b: bone(m).update(ParentIndex=0))
                                            expect_reject('nonidentity_ibm', lambda m,b: bone(m)['InverseBindMatrix'].__setitem__(0, 2.0))
                                            expect_reject('malformed_ibm', lambda m,b: bone(m).update(InverseBindMatrix=identity[:-1]))
                                            expect_reject('malformed_matrix', lambda m,b: bone(m).update(LocalTransform=identity[:-1]))
                                            expect_reject('nonfinite_matrix', lambda m,b: bone(m)['LocalTransform'].__setitem__(0, float('nan')))
                                            expect_reject('projective_matrix', lambda m,b: bone(m)['LocalTransform'].__setitem__(3, 0.1))
                                            expect_reject('bind_trs_mismatch', lambda m,b: bone(m)['BindScale'].__setitem__(0, 10.0))
                                            expect_reject('bind_translation_mismatch', lambda m,b: bone(m)['BindTranslation'].__setitem__(0, 10.0))
                                            expect_reject('bind_quaternion_nonunit', lambda m,b: bone(m).update(BindRotation=[0.0,0.0,0.0,2.0]))
                                            expect_reject('bind_nonfinite', lambda m,b: bone(m)['BindScale'].__setitem__(0, float('inf')))
                                            for field in ['Translation', 'Rotation', 'Scale']:
                                                expect_reject('missing_bind_' + field.lower(), lambda m,b,field=field: bone(m).pop('Bind' + field))
                                            expect_reject('vertex_buffer_short', lambda m,b: b.__setitem__(primitive(m)['VertexBuffer'], b[primitive(m)['VertexBuffer']][:-1]))
                                            expect_reject('vertex_buffer_long', lambda m,b: b.__setitem__(primitive(m)['VertexBuffer'], b[primitive(m)['VertexBuffer']] + b'\x00'))
                                            expect_reject('vertex_count', lambda m,b: primitive(m).update(VertexCount=4))
                                            expect_reject('nonfinite_vertex', lambda m,b: put_float(b, primitive(m)['VertexBuffer'], 0, float('nan')))
                                            expect_reject('influence_count', lambda m,b: primitive(m)['Skin'].update(InfluenceCount=2))
                                            expect_reject('influence_buffer_short', lambda m,b: b.__setitem__(primitive(m)['Skin']['InfluenceBuffer'], b[primitive(m)['Skin']['InfluenceBuffer']][:-1]))
                                            expect_reject('blended_weights', lambda m,b: put_skin(m,b,[0,0,0,0],[0.5,0.5,0.0,0.0]))
                                            expect_reject('zero_weights', lambda m,b: put_skin(m,b,[0,0,0,0],[0.0,0.0,0.0,0.0]))
                                            expect_reject('nonfinite_weight', lambda m,b: put_skin(m,b,[0,0,0,0],[float('nan'),0.0,0.0,0.0]))
                                            expect_reject('active_joint_range', lambda m,b: put_skin(m,b,[99,0,0,0],[1.0,0.0,0.0,0.0]))
                                            expect_reject('invalid_skin_skeleton', lambda m,b: primitive(m)['Skin'].update(SkeletonIndex=999))
                                            expect_reject('incomplete_triangle', lambda m,b: primitive(m).update(IndexCount=2))
                                            expect_reject('triangle_index_range', lambda m,b: b.__setitem__(primitive(m)['IndexBuffer'], struct.pack('<3i',0,1,99)))
                                            expect_reject('placed_node', lambda m,b: m['Nodes'][0]['Transform'].__setitem__(12, 1.0))

                                            def placed_ancestor(manifest, buffers):
                                                transform = identity.copy()
                                                transform[12] = 1.0
                                                manifest['Nodes'].append({'Transform': transform, 'ChildNodeIndices': [0]})
                                            expect_reject('placed_ancestor', placed_ancestor)
                                            expect_reject('node_cycle', lambda m,b: m['Nodes'][0].update(ChildNodeIndices=[0]))
                                            expect_reject('node_child_range', lambda m,b: m['Nodes'][0].update(ChildNodeIndices=[999]))
                                            expect_reject('morph_targets', lambda m,b: primitive(m).update(MorphTargets=[{}]))
                                            expect_reject('morph_animation', lambda m,b: m['Animations'][0].update(MorphChannel={'MeshIndex':0}))
                                            expect_reject('channel_times_short', lambda m,b: b.__setitem__(channel(m)['TimesBuffer'], b[channel(m)['TimesBuffer']][:-1]))
                                            expect_reject('channel_values_short', lambda m,b: b.__setitem__(channel(m)['ValuesBuffer'], b[channel(m)['ValuesBuffer']][:-1]))
                                            expect_reject('channel_duplicate', lambda m,b: m['Animations'][0]['Channels'].append(copy.deepcopy(channel(m))))
                                            expect_reject('channel_nonfinite', lambda m,b: put_float(b, channel(m)['ValuesBuffer'], 0, float('nan')))
                                            expect_reject('channel_quaternion_nonunit', lambda m,b: b.__setitem__(channel(m,'Rotation')['ValuesBuffer'], struct.pack('<8f',0,0,0,2,0,0,0,1)))
                                            expect_reject('channel_zero_keys', lambda m,b: channel(m).update(KeyCount=0))
                                            expect_reject('channel_stride', lambda m,b: channel(m).update(ValueStride=4))
                                            expect_reject('channel_bone_range', lambda m,b: channel(m).update(BoneIndex=99))
                                            expect_reject('channel_skeleton_range', lambda m,b: channel(m).update(SkeletonIndex=999))
                                            expect_reject('channel_property', lambda m,b: channel(m).update(Property='Unknown'))
                                            expect_reject('channel_interpolation', lambda m,b: channel(m).update(Interpolation='CubicSpline'))
                                            expect_reject('channel_negative_time', lambda m,b: put_float(b, channel(m)['TimesBuffer'], 0, -1.0))
                                            expect_reject('channel_nonfinite_time', lambda m,b: put_float(b, channel(m)['TimesBuffer'], 0, float('inf')))
                                            expect_reject('channel_repeated_time', lambda m,b: put_float(b, channel(m)['TimesBuffer'], 1, 0.0))
                                            expect_reject('channel_reverse_time', lambda m,b: b.__setitem__(channel(m)['TimesBuffer'], struct.pack('<2f',0.5,0.0)))

                                            def add_ordinary_sibling(manifest):
                                                manifest['Skeletons'].append({'Name': 'ordinary_sibling', 'RootTransform': identity.copy(),
                                                    'Bones': [{'Name': 'flat_joint', 'ParentIndex': -1,
                                                               'LocalTransform': identity.copy(), 'InverseBindMatrix': identity.copy()}]})
                                                sibling_channel = copy.deepcopy(channel(manifest))
                                                sibling_channel['SkeletonIndex'] = 1
                                                return sibling_channel
                                            def combined_clip(manifest, buffers):
                                                manifest['Animations'][0]['Channels'].append(add_ordinary_sibling(manifest))
                                            expect_reject('multiple_rigs_in_marked_clip', combined_clip)
                                            separate_clips = copy.deepcopy(original)
                                            sibling_channel = add_ordinary_sibling(separate_clips)
                                            separate_clips['Animations'].append({'Name': 'separate_ordinary_clip', 'Channels': [sibling_channel]})
                                            assert len(validate(separate_clips, original_buffers)[0]) == 1

                                            # Zero-weight joint slots do not contribute, so only the active lane is bounded.
                                            alternate_buffers = original_buffers.copy()
                                            put_skin(original, alternate_buffers, [999,-20,99,0], [0.0,0.0,0.0,1.0])
                                            assert len(validate(original, alternate_buffers)[0]) == 1
                                            for marker in ['absent', None]:
                                                ordinary = copy.deepcopy(original)
                                                if marker == 'absent':
                                                    ordinary['Skeletons'][0].pop('BindMode')
                                                else:
                                                    ordinary['Skeletons'][0]['BindMode'] = None
                                                primitive(ordinary)['Skin']['SkeletonIndex'] = 999
                                                assert validate(ordinary, original_buffers) == {}
                                            try:
                                                helper._local_bind_trs(bone(original))
                                            except RuntimeError as error:
                                                assert 'unsupported non-rigid bind matrix' in str(error)
                                            else:
                                                raise AssertionError('ordinary non-rigid bind guard was weakened')
                                            assert scene_counts == (len(bpy.data.objects), len(bpy.data.armatures), len(bpy.data.actions))

                                            # Partial translation-only animation must retain the authored rotation
                                            # and collapsed scale, and Step must remain constant between keys.
                                            partial = copy.deepcopy(original)
                                            translation_channel = channel(partial)
                                            translation_channel['Interpolation'] = 'Step'
                                            partial['Animations'][0]['Channels'] = [translation_channel]
                                            validated = validate(partial, original_buffers)
                                            helper._clear_scene()
                                            armatures = helper._make_armatures(partial, Matrix.Identity(4), validated)
                                            armature, names = armatures[0]
                                            pose_bone = armature.pose.bones[names[0]]
                                            source = bone(original)['LocalTransform']
                                            # Independent transpose of the source matrix, not helper TRS/recomposition.
                                            expected = Matrix(tuple(tuple(source[column * 4 + row] for column in range(4)) for row in range(4)))
                                            maximum_error = 0.0
                                            def assert_pose(matrix):
                                                global maximum_error
                                                bpy.context.view_layer.update()
                                                error = max(abs(pose_bone.matrix[row][column] - matrix[row][column])
                                                            for row in range(4) for column in range(4))
                                                maximum_error = max(maximum_error, error)
                                                assert error <= 1.0e-5, error
                                                assert any(value == 0.0 for value in pose_bone.scale)
                                            assert_pose(expected)
                                            assert max(abs(armature.data.bones[names[0]].matrix_local[row][column] - (1.0 if row == column else 0.0))
                                                       for row in range(4) for column in range(4)) == 0.0
                                            with packed(original_buffers) as package:
                                                helper._make_animations(partial, armatures, package, None, validated)
                                            scene = bpy.context.scene
                                            frame = 0.25 * scene.render.fps
                                            scene.frame_set(math.floor(frame), subframe=frame % 1.0)
                                            assert_pose(expected)
                                            frame = 0.5 * scene.render.fps
                                            scene.frame_set(math.floor(frame), subframe=frame % 1.0)
                                            expected.translation = (6.0, 7.0, 8.0)
                                            assert_pose(expected)
                                            action = armature.animation_data.action
                                            if hasattr(action, 'layers') and hasattr(action, 'slots'):
                                                curves = action.layers[0].strips[0].channelbag(action.slots[0]).fcurves
                                            else:
                                                curves = action.fcurves
                                            assert len(curves) == 3
                                            assert all(point.interpolation == 'CONSTANT' for curve in curves for point in curve.keyframe_points)
                                            result = {'rejected': rejected, 'ordinary_guard_preserved': True,
                                                      'preflight_did_not_create_scene_data': True, 'partial_step_defaults_passed': True,
                                                      'maximum_pose_error': maximum_error, 'blender_version': bpy.app.version_string}
                                            with open(report_path, 'w', encoding='utf-8') as output:
                                                json.dump(result, output, indent=2)
                                            print('JOINT_LOCAL_HELPER_VALIDATION_PASS ' + str(len(rejected)))
                                            """;

    [Fact]
    public async Task Blender_IndependentPreflightRejectsMalformedPackagesAndKeepsPartialStepDefaults()
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var importer = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender) || !File.Exists(importer),
            "Set NEVERSOFT_BLENDER_HELPER and provide the packaged importer for joint-local helper validation.");

        var outputDirectory = Path.Combine(FindOutputRoot(), "bind-helper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);
        testOutput.WriteLine($"Retained joint-local helper evidence: {outputDirectory}");
        var packagePath = Path.Combine(outputDirectory, "valid.zip");
        await using (var stream = File.Create(packagePath))
        {
            BlendPackageWriter.Write(CreateDocument(), stream, Path.Combine(outputDirectory, "unused.blend"));
        }

        var scriptPath = Path.Combine(outputDirectory, "validate_helper.py");
        var reportPath = Path.Combine(outputDirectory, "validation.json");
        var cancellation = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(scriptPath, InspectionScript, cancellation);

        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python", scriptPath,
                     "--", importer, packagePath, reportPath
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Blender did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var cancelled = false;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            cancelled = true;
        }

        var output = await stdout + "\n" + await stderr;
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "inspection.log"),
            $"Blender PID {process.Id}; exit {process.ExitCode}; cancelled {cancelled}\n{output}",
            CancellationToken.None);
        Assert.False(cancelled, $"Blender helper validation timed out or was cancelled:\n{output}");
        Assert.True(process.ExitCode == 0, $"Blender helper validation failed ({process.ExitCode}):\n{output}");
        Assert.True(File.Exists(reportPath), output);
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, cancellation));
        var rejected = report.RootElement.GetProperty("rejected").EnumerateArray()
            .Select(static item => item.GetString()).ToArray();
        Assert.True(rejected.Length >= 40, output);
        Assert.Contains("unknown_mode", rejected);
        Assert.Contains("invalid_skin_skeleton", rejected);
        Assert.Contains("missing_bind_scale", rejected);
        Assert.Contains("bind_trs_mismatch", rejected);
        Assert.Contains("channel_duplicate", rejected);
        Assert.True(report.RootElement.GetProperty("ordinary_guard_preserved").GetBoolean());
        Assert.True(report.RootElement.GetProperty("preflight_did_not_create_scene_data").GetBoolean());
        Assert.True(report.RootElement.GetProperty("partial_step_defaults_passed").GetBoolean());
        Assert.InRange(report.RootElement.GetProperty("maximum_pose_error").GetDouble(), 0.0, 1e-5);
    }

    private static ModelDocument CreateDocument()
    {
        var document = new ModelDocument { Name = "helper_validation", SourceKind = ModelSourceKind.Generic };
        var rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(.3f, -.2f, .5f));
        var skeleton = new ModelSkeleton
        {
            Name = "explicit_semantics_not_format",
            BindMode = ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind
        };
        skeleton.Bones.Add(new ModelBone
        {
            Name = "flat_joint",
            LocalTransform = Matrix4x4.CreateScale(2f, 3f, 0f) * Matrix4x4.CreateFromQuaternion(rotation) *
                             Matrix4x4.CreateTranslation(3f, -2f, 5f),
            InverseBindMatrix = Matrix4x4.Identity
        });
        document.Skeletons.Add(skeleton);
        var mesh = new ModelMesh { Name = "raw_local" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
            MaterialIndex = -1,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitY, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitY, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitY, Vector3.UnitY, Vector4.One, Vector2.Zero)
            ],
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences =
                    [ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)]
            }
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, "identity_node", mesh);
        var animation = new ModelAnimation { Name = "partial_basis_witness" };
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 0,
            BoneIndex = 0,
            Property = ModelAnimationProperty.Translation,
            Times = [0f, .5f],
            Values = [3f, -2f, 5f, 6f, 7f, 8f]
        });
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 0,
            BoneIndex = 0,
            Property = ModelAnimationProperty.Rotation,
            Times = [0f, .5f],
            Values = [rotation.X, rotation.Y, rotation.Z, rotation.W, rotation.X, rotation.Y, rotation.Z, rotation.W]
        });
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 0,
            BoneIndex = 0,
            Property = ModelAnimationProperty.Scale,
            Times = [0f, .5f],
            Values = [2f, 3f, 0f, 4f, 5f, 0f]
        });
        document.Animations.Add(animation);
        return document;
    }

    private string FindOutputRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        return paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
    }
}
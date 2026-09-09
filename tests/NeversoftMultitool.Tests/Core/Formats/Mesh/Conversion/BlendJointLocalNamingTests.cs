using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Joint indices remain authoritative when Blender changes or escapes bone names.</summary>
public sealed class BlendJointLocalNamingTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const string Inspection = """
                                      import bpy, json, math, os, sys
                                      output = sys.argv[sys.argv.index('--') + 1]
                                      with open(os.path.join(output, 'expected.json'), encoding='utf-8') as f:
                                          expected = json.load(f)
                                      checks, maximum = 0, 0.0
                                      actual_names = []

                                      def inspect_pose(positions):
                                          global checks, maximum
                                          graph = bpy.context.evaluated_depsgraph_get()
                                          obj = next(obj for obj in bpy.context.scene.objects if obj.type == 'MESH')
                                          evaluated = obj.evaluated_get(graph)
                                          mesh = evaluated.to_mesh()
                                          try:
                                              assert len(mesh.vertices) == len(positions)
                                              for index, (vertex, target) in enumerate(zip(mesh.vertices, positions)):
                                                  point = evaluated.matrix_world @ vertex.co
                                                  error = math.dist(tuple(point), target)
                                                  maximum = max(maximum, error)
                                                  assert error <= 5e-5, (index // 3, index % 3, tuple(point), target, error)
                                          finally:
                                              evaluated.to_mesh_clear()
                                          checks += 1

                                      for mode in ('default', 'animated'):
                                          bpy.ops.wm.open_mainfile(filepath=os.path.join(output, mode + '.blend'))
                                          for reopened in (False, True):
                                              if reopened:
                                                  path = os.path.join(output, mode + '-reopened.blend')
                                                  bpy.ops.wm.save_as_mainfile(filepath=path)
                                                  bpy.ops.wm.open_mainfile(filepath=path)
                                              armature = next(obj for obj in bpy.context.scene.objects if obj.type == 'ARMATURE')
                                              names = [bone.name for bone in armature.data.bones]
                                              assert len(names) == expected['BoneCount'] and len(set(names)) == len(names)
                                              # Both explicit suffix collisions and UTF-8 truncation are exercised.
                                              long_ascii = [name for name in names if name.startswith('x' * 20)]
                                              long_unicode = [name for name in names if name.startswith('é' * 10)]
                                              assert len(long_ascii) == 2 and all(len(name.encode('utf-8')) < 90 for name in long_ascii)
                                              assert len(long_unicode) == 1 and len(long_unicode[0].encode('utf-8')) < 90
                                              actual_names.append(names)
                                              if mode == 'default':
                                                  assert armature.animation_data is None or armature.animation_data.action is None
                                                  inspect_pose(expected['Default'])
                                              else:
                                                  action = armature.animation_data.action
                                                  if hasattr(action, 'slots'):
                                                      curves = [curve for layer in action.layers for strip in layer.strips
                                                                for bag in strip.channelbags for curve in bag.fcurves]
                                                  else:
                                                      curves = list(action.fcurves)
                                                  assert len(curves) == expected['BoneCount'] * 10
                                                  assert len({(curve.data_path, curve.array_index) for curve in curves}) == len(curves)
                                                  for curve in curves:
                                                      armature.path_resolve(curve.data_path)
                                                      assert len(curve.keyframe_points) == 3
                                                  for frame, positions in enumerate(expected['Frames']):
                                                      key_frame = frame * .5 * bpy.context.scene.render.fps
                                                      bpy.context.scene.frame_set(math.floor(key_frame), subframe=key_frame % 1)
                                                      inspect_pose(positions)
                                      with open(os.path.join(output, 'report.json'), 'w', encoding='utf-8') as f:
                                          json.dump({'poseChecks': checks, 'maxPositionError': maximum, 'actualNames': actual_names}, f, indent=2)
                                      """;

    private static readonly string[] SourceNames =
    [
        "joint", "joint_0002", "joint", "quoted\"joint", "slash\\joint",
        new string('x', 90) + "_a", new string('x', 90) + "_b", new('é', 45)
    ];

    private static readonly Vector3[] LocalTriangle =
        [new(.2f, .3f, .4f), new(1.2f, .3f, .4f), new(.2f, 1.3f, .4f)];

    [Fact]
    public async Task Export_RenamedAndEscapedJointsPreserveIndexBasedPosesAfterReopen()
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender),
            "Set NEVERSOFT_BLENDER_HELPER to run the saved joint-name regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "bind-names-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        testOutput.WriteLine($"Retained joint-name evidence: {output}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        foreach (var animated in new[] { false, true })
        {
            var document = CreateDocument(animated);
            var result = new BlendModelExporter().Export(document, new MeshExportRequest
            {
                OutputDirectory = output,
                OutputStem = animated ? "animated" : "default",
                BlenderHelperPath = blender,
                CancellationToken = timeout.Token
            });
            Assert.Single(result.OutputPaths);
            Assert.Equal(SourceNames, document.Skeletons[0].Bones.Select(bone => bone.Name));
        }

        var expected = new
        {
            BoneCount = SourceNames.Length,
            SourceNames,
            Default = ExpectedPositions(-1),
            Frames = Enumerable.Range(0, 3).Select(ExpectedPositions).ToArray()
        };
        await File.WriteAllTextAsync(Path.Combine(output, "expected.json"),
            JsonSerializer.Serialize(expected), timeout.Token);
        var script = Path.Combine(output, "inspect.py");
        await File.WriteAllTextAsync(script, Inspection, timeout.Token);
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1", "--python", script, "--", output
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Blender did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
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

        var log = await stdout + "\n" + await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "inspection.log"),
            $"PID {process.Id}; exit {process.ExitCode}; cancelled {cancelled}\n{log}", CancellationToken.None);
        Assert.False(cancelled, log);
        Assert.True(process.ExitCode == 0, log);
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "report.json"), TestContext.Current.CancellationToken));
        Assert.Equal(8, report.RootElement.GetProperty("poseChecks").GetInt32());
        Assert.InRange(report.RootElement.GetProperty("maxPositionError").GetDouble(), 0, 5e-5);
    }

    private static ModelDocument CreateDocument(bool animated)
    {
        var document = new ModelDocument { Name = "joint_names", SourceKind = ModelSourceKind.Generic };
        var skeleton = new ModelSkeleton
        {
            Name = "rig",
            BindMode = ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind
        };
        var animation = new ModelAnimation { Name = "motion" };
        for (var joint = 0; joint < SourceNames.Length; joint++)
        {
            skeleton.Bones.Add(new ModelBone { Name = SourceNames[joint], LocalTransform = Pose(joint, -1) });
            var translations = new List<float>();
            var rotations = new List<float>();
            var scales = new List<float>();
            for (var frame = 0; frame < 3; frame++)
            {
                var (translation, rotation, scale) = Components(joint, frame);
                translations.AddRange([translation.X, translation.Y, translation.Z]);
                rotations.AddRange([rotation.X, rotation.Y, rotation.Z, rotation.W]);
                scales.AddRange([scale.X, scale.Y, scale.Z]);
            }

            foreach (var (property, values) in new[]
                     {
                         (ModelAnimationProperty.Translation, translations),
                         (ModelAnimationProperty.Rotation, rotations),
                         (ModelAnimationProperty.Scale, scales)
                     })
            {
                animation.Channels.Add(new ModelAnimationChannel
                {
                    SkeletonIndex = 0,
                    BoneIndex = joint,
                    Property = property,
                    Times = [0, .5f, 1],
                    Values = values.ToArray()
                });
            }
        }

        document.Skeletons.Add(skeleton);
        if (animated)
        {
            document.Animations.Add(animation);
        }

        document.Materials.Add(new RenderMaterial { Name = "plain" });
        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangles_by_source_joint_index",
            MaterialIndex = 0,
            Vertices = Enumerable.Range(0, SourceNames.Length).SelectMany(_ => LocalTriangle)
                .Select(position => new ModelVertex(position, Vector3.UnitZ, Vector4.One, Vector2.Zero)).ToArray(),
            Indices = Enumerable.Range(0, SourceNames.Length * 3).ToArray(),
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences = Enumerable.Range(0, SourceNames.Length)
                    .SelectMany(joint => Enumerable.Repeat(ModelBoneInfluences.Single(joint), 3)).ToArray()
            }
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, "triangles", mesh);
        return document;
    }

    private static (Vector3 Translation, Quaternion Rotation, Vector3 Scale) Components(int joint, int frame)
    {
        return frame < 0
            ? (new Vector3(3 * joint, joint, 2 + .2f * joint),
                Quaternion.CreateFromYawPitchRoll(.05f * joint, -.03f * joint, .02f * joint),
                new Vector3(1 + .1f * joint, 2, 0))
            : (new Vector3(3 * joint + frame, joint - .5f * frame, 2 + .2f * joint),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (frame + 1) * .2f + joint * .01f),
                new Vector3(1 + .1f * joint, 1 + frame * .2f, 0));
    }

    private static Matrix4x4 Pose(int joint, int frame)
    {
        var (translation, rotation, scale) = Components(joint, frame);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation)
                                            * Matrix4x4.CreateTranslation(translation);
    }

    private static float[][] ExpectedPositions(int frame)
    {
        return Enumerable.Range(0, SourceNames.Length).SelectMany(joint => LocalTriangle.Select(local =>
        {
            var source = Vector3.Transform(local, Pose(joint, frame));
            // Independent explicit source Y-up -> Blender Z-up conversion.
            return new[] { source.X, -source.Z, source.Y };
        })).ToArray();
    }
}
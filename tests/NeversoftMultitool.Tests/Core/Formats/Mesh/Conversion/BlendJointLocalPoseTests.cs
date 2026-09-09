using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Independent synthetic controls for explicit joint-local, identity-IBM skins.</summary>
public sealed class BlendJointLocalPoseTests(TestPaths paths)
{
    private static readonly int[] JointIndices = [0, 1, 2];

    private const string BlenderInspection = """
                                             import bpy, json, math, os, sys
                                             from mathutils import Matrix
                                             output = sys.argv[sys.argv.index('--') + 1]
                                             with open(os.path.join(output, 'expected.json'), encoding='utf-8') as f:
                                                 expected = json.load(f)
                                             max_error, checks = 0.0, 0
                                             def check(points):
                                                 global max_error, checks
                                                 armatures = [o for o in bpy.context.scene.objects if o.type == 'ARMATURE']
                                                 assert len(armatures) == 1
                                                 arm = armatures[0]
                                                 assert len(arm.data.bones) == 4
                                                 for b in arm.data.bones:
                                                     assert b.parent is None
                                                     assert max(abs(b.matrix_local[r][c] - float(r == c))
                                                                for r in range(4) for c in range(4)) < 1e-7
                                                 for index in range(3):
                                                     assert arm.pose.bones['joint_' + str(index)].scale[index] == 0.0
                                                 meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
                                                 assert len(meshes) == 1
                                                 obj = meshes[0]
                                                 assert len(obj.data.vertices) == 12 and len(obj.data.polygons) == 5
                                                 assert obj.modifiers[0].object == arm
                                                 for matrix in (obj.matrix_basis, obj.matrix_parent_inverse):
                                                     assert max(abs(matrix[r][c] - float(r == c))
                                                                for r in range(4) for c in range(4)) == 0.0
                                                 assert max(abs(obj.matrix_world[r][c] - arm.matrix_world[r][c])
                                                            for r in range(4) for c in range(4)) < 1e-7
                                                 evaluated = obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
                                                 mesh = evaluated.to_mesh()
                                                 try:
                                                     assert len(mesh.vertices) == 12 and len(mesh.polygons) == 5
                                                     for vertex, target in zip(mesh.vertices, points):
                                                         point = evaluated.matrix_world @ vertex.co
                                                         error = max(abs(point[i] - target[i]) for i in range(3))
                                                         assert math.isfinite(error) and error < 3e-6, (vertex.index, point[:], target, error)
                                                         max_error = max(max_error, error)
                                                 finally:
                                                     evaluated.to_mesh_clear()
                                                 checks += 1
                                             for name in ('default', 'animated'):
                                                 bpy.ops.wm.open_mainfile(filepath=os.path.join(output, name + '.blend'))
                                                 for reopened in (False, True):
                                                     if reopened:
                                                         copy = os.path.join(output, name + '-reopened.blend')
                                                         bpy.ops.wm.save_as_mainfile(filepath=copy)
                                                         bpy.ops.wm.open_mainfile(filepath=copy)
                                                     if name == 'default':
                                                         assert len(bpy.data.actions) == 0
                                                         assert bpy.context.scene.frame_start == 1 and bpy.context.scene.frame_end == 250
                                                         check(expected['Default'])
                                                     else:
                                                         assert len(bpy.data.actions) == 1
                                                         assert bpy.context.scene.frame_start == 0 and bpy.context.scene.frame_end == 2
                                                         # Preserve the exporter's actual FPS and sample the three
                                                         # source key times, including fractional Blender frames.
                                                         for source_frame, points in enumerate(expected['Frames']):
                                                             frame = source_frame / 30.0 * bpy.context.scene.render.fps
                                                             bpy.context.scene.frame_set(math.floor(frame), subframe=frame % 1)
                                                             check(points)
                                             with open(os.path.join(output, 'report.json'), 'w', encoding='utf-8') as f:
                                                 json.dump({'poseChecks': checks, 'maxError': max_error}, f, indent=2)
                                             """;

    private static readonly Vector3[] BindScales =
        [new(0, 2, .5f), new(-.5f, 0, 1.5f), new(1.2f, -.6f, 0), Vector3.Zero];

    [Fact]
    public void Package_ExplicitModeRetainsMatricesAndAccurateSingularTrs()
    {
        var document = CreateDocument();
        foreach (var frame in new[] { -1, 0, 1, 2 })
        {
            var positions = JointIndices.Select(bone => Vector3.Transform(Vector3.Zero, Pose(bone, frame)))
                .ToArray();
            Assert.True(Vector3.Cross(positions[1] - positions[0], positions[2] - positions[0]).Length() > 1,
                "Coincident raw coordinates must separate into a genuinely drawable triangle.");
        }

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "joint_local.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var skeleton = manifest.RootElement.GetProperty("Skeletons")[0];
        Assert.Equal("FlatJointLocalIdentityInverseBindV1", skeleton.GetProperty("BindMode").GetString());
        var bones = skeleton.GetProperty("Bones");
        for (var i = 0; i < bones.GetArrayLength(); i++)
        {
            var bone = bones[i];
            var t = ReadFloats(bone.GetProperty("BindTranslation"));
            var q = ReadFloats(bone.GetProperty("BindRotation"));
            var s = ReadFloats(bone.GetProperty("BindScale"));
            Assert.Equal(3, t.Length);
            Assert.Equal(4, q.Length);
            Assert.Equal(3, s.Length);
            var reconstructed = Trs(new Vector3(s[0], s[1], s[2]), new Quaternion(q[0], q[1], q[2], q[3]),
                new Vector3(t[0], t[1], t[2]));
            AssertMatrixClose(document.Skeletons[0].Bones[i].LocalTransform, reconstructed, 2e-6f);
            Assert.Equal(MatrixValues(document.Skeletons[0].Bones[i].LocalTransform),
                ReadFloats(bone.GetProperty("LocalTransform")));
            Assert.Equal(MatrixValues(Matrix4x4.Identity), ReadFloats(bone.GetProperty("InverseBindMatrix")));
            Assert.Equal(BindScales[i].X.Equals(0f), s[0].Equals(0f));
            Assert.Equal(BindScales[i].Y.Equals(0f), s[1].Equals(0f));
            Assert.Equal(BindScales[i].Z.Equals(0f), s[2].Equals(0f));
        }
    }

    [Fact]
    public void Package_StandardModeDoesNotInferNewRepresentationOrWriteNewFields()
    {
        var document = CreateDocument(false);
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "ordinary.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var skeleton = manifest.RootElement.GetProperty("Skeletons")[0];
        Assert.False(skeleton.TryGetProperty("BindMode", out _));
        foreach (var bone in skeleton.GetProperty("Bones").EnumerateArray())
        {
            Assert.False(bone.TryGetProperty("BindTranslation", out _));
            Assert.False(bone.TryGetProperty("BindRotation", out _));
            Assert.False(bone.TryGetProperty("BindScale", out _));
        }
    }

    [Fact]
    public void Package_OrdinaryPlacedSiblingAndSeparateClipRemainAllowed()
    {
        var document = CreateDocument();
        AddOrdinarySibling(document);
        var animation = new ModelAnimation { Name = "ordinary_motion" };
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 1,
            BoneIndex = 0,
            Property = ModelAnimationProperty.Translation,
            Times = [0, 1],
            Values = [0, 0, 0, 1, 2, 3]
        });
        document.Animations.Add(animation);
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "mixed.blend");
        Assert.True(package.Length > 0);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("inverse_bind")]
    [InlineData("shear")]
    [InlineData("nonfinite_bind")]
    [InlineData("root")]
    [InlineData("node")]
    [InlineData("ancestor")]
    [InlineData("two_weights")]
    [InlineData("unnormalized_weight")]
    [InlineData("negative_weight")]
    [InlineData("nonfinite_weight")]
    [InlineData("joint_index")]
    [InlineData("skeleton_index")]
    [InlineData("missing_influence")]
    [InlineData("nonfinite_vertex")]
    [InlineData("channel_length")]
    [InlineData("channel_nonfinite")]
    [InlineData("channel_quaternion")]
    [InlineData("channel_time_order")]
    [InlineData("duplicate_channel")]
    [InlineData("unknown_mode")]
    [InlineData("invalid_child")]
    [InlineData("node_cycle")]
    [InlineData("channel_skeleton")]
    [InlineData("channel_bone")]
    [InlineData("channel_negative_time")]
    [InlineData("channel_nonfinite_time")]
    [InlineData("channel_cubic")]
    [InlineData("multi_rig_clip")]
    public void Package_InvalidExplicitContractRejectsBeforeWriting(string defect)
    {
        var document = CreateDocument();
        var skeleton = document.Skeletons[0];
        var bone = skeleton.Bones[0];
        var primitive = document.Meshes[0].Primitives[0];
        switch (defect)
        {
            case "parent":
                skeleton.Bones[0] = ReplaceBone(bone, 1);
                break;
            case "inverse_bind":
                skeleton.Bones[0] = ReplaceBone(bone, inverse: Matrix4x4.CreateTranslation(1, 0, 0));
                break;
            case "shear":
                var shear = Matrix4x4.Identity;
                shear.M12 = .25f;
                skeleton.Bones[0] = ReplaceBone(bone, local: shear);
                break;
            case "nonfinite_bind":
                var nonfinite = Matrix4x4.Identity;
                nonfinite.M11 = float.NaN;
                skeleton.Bones[0] = ReplaceBone(bone, local: nonfinite);
                break;
            case "root":
            case "unknown_mode":
                var replacement = new ModelSkeleton
                {
                    Name = skeleton.Name,
                    RootTransform = defect == "root" ? Matrix4x4.CreateTranslation(1, 0, 0) : Matrix4x4.Identity,
                    BindMode = defect == "unknown_mode" ? (ModelSkeletonBindMode)999 : skeleton.BindMode
                };
                replacement.Bones.AddRange(skeleton.Bones);
                document.Skeletons[0] = replacement;
                break;
            case "node":
                document.Nodes[0] = new ModelNode
                {
                    Name = "moved",
                    MeshIndex = 0,
                    Transform = Matrix4x4.CreateTranslation(1, 0, 0)
                };
                break;
            case "ancestor":
                var ancestor = new ModelNode { Name = "ancestor", Transform = Matrix4x4.CreateScale(2) };
                ancestor.ChildNodeIndices.Add(0);
                document.Nodes.Add(ancestor);
                break;
            case "invalid_child":
                document.Nodes[0].ChildNodeIndices.Add(999);
                break;
            case "node_cycle":
                document.Nodes[0].ChildNodeIndices.Add(0);
                break;
            case "missing_influence":
                document.Meshes[0].Primitives[0] = CopyPrimitive(primitive,
                    primitive.Skin!.Influences[..^1]);
                break;
            case "nonfinite_vertex":
                primitive.Vertices[0] = new ModelVertex(new Vector3(float.PositiveInfinity, 0, 0),
                    Vector3.UnitZ, Vector4.One, Vector2.Zero);
                break;
            case "two_weights":
                primitive.Skin!.Influences[0] = new ModelBoneInfluences(0, 1, 0, 0, .5f, .5f, 0, 0);
                break;
            case "unnormalized_weight":
                primitive.Skin!.Influences[0] = new ModelBoneInfluences(0, 0, 0, 0, .75f, 0, 0, 0);
                break;
            case "negative_weight":
                primitive.Skin!.Influences[0] = new ModelBoneInfluences(0, 0, 0, 0, 1, -.1f, 0, 0);
                break;
            case "nonfinite_weight":
                primitive.Skin!.Influences[0] = new ModelBoneInfluences(0, 0, 0, 0, 1, float.NaN, 0, 0);
                break;
            case "joint_index":
                primitive.Skin!.Influences[0] = ModelBoneInfluences.Single(skeleton.Bones.Count);
                break;
            case "skeleton_index":
                document.Meshes[0].Primitives[0] = new ModelPrimitive
                {
                    Name = primitive.Name,
                    Vertices = primitive.Vertices,
                    Indices = primitive.Indices,
                    Skin = new ModelSkinBinding { SkeletonIndex = 999, Influences = primitive.Skin!.Influences }
                };
                break;
            case "channel_length":
                document.Animations[0].Channels[0] = Channel(0, ModelAnimationProperty.Translation, [0, 1], [0, 0, 0]);
                break;
            case "channel_nonfinite":
                document.Animations[0].Channels[0].Values[0] = float.NaN;
                break;
            case "channel_quaternion":
                var rotation = document.Animations[0].Channels
                    .First(c => c.Property == ModelAnimationProperty.Rotation);
                Array.Clear(rotation.Values, 0, 4);
                break;
            case "channel_time_order":
                document.Animations[0].Channels[0].Times[0] = 2;
                break;
            case "channel_negative_time":
                document.Animations[0].Channels[0].Times[0] = -1;
                break;
            case "channel_nonfinite_time":
                document.Animations[0].Channels[0].Times[0] = float.PositiveInfinity;
                break;
            case "multi_rig_clip":
                AddOrdinarySibling(document);
                document.Animations[0].Channels.Add(new ModelAnimationChannel
                {
                    SkeletonIndex = 1,
                    BoneIndex = 0,
                    Property = ModelAnimationProperty.Translation,
                    Times = [0],
                    Values = [0, 0, 0]
                });
                break;
            case "channel_skeleton":
            case "channel_bone":
            case "channel_cubic":
                document.Animations[0].Channels[0] = new ModelAnimationChannel
                {
                    SkeletonIndex = defect == "channel_skeleton" ? 999 : 0,
                    BoneIndex = defect == "channel_bone" ? 999 : 0,
                    Property = ModelAnimationProperty.Translation,
                    Times = [0],
                    Values = [0, 0, 0],
                    Interpolation = defect == "channel_cubic"
                        ? ModelAnimationInterpolation.CubicSpline
                        : ModelAnimationInterpolation.Linear
                };
                break;
            case "duplicate_channel":
                document.Animations[0].Channels.Add(document.Animations[0].Channels[0]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect));
        }

        using var package = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => BlendPackageWriter.Write(document, package, "bad.blend"));
        Assert.Equal(0, package.Length);
    }

    [Fact]
    public async Task Export_AuthoredDefaultAndAllKeysSurviveBlenderSaveReopen()
    {
        var blender = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(blender) || !File.Exists(blender),
            "Set NEVERSOFT_BLENDER_HELPER to run the real Blender joint-local regression.");
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir!, "blend-joint-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(output);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        foreach (var animated in new[] { false, true })
        {
            var document = CreateDocument(animated: animated);
            var result = new BlendModelExporter().Export(document, new MeshExportRequest
            {
                OutputDirectory = output,
                OutputStem = animated ? "animated" : "default",
                BlenderHelperPath = blender,
                CancellationToken = deadline.Token
            });
            Assert.Single(result.OutputPaths);
        }

        var scriptPath = Path.Combine(output, "inspect.py");
        await File.WriteAllTextAsync(scriptPath, BlenderInspection, deadline.Token);
        var expected = new
        {
            Default = ExpectedPositions(-1),
            Frames = Enumerable.Range(0, 3).Select(ExpectedPositions).ToArray()
        };
        await File.WriteAllTextAsync(Path.Combine(output, "expected.json"),
            JsonSerializer.Serialize(expected), deadline.Token);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(blender)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        foreach (var argument in new[]
                 {
                     "--background", "--factory-startup", "--python-exit-code", "1",
                     "--python", scriptPath, "--", output
                 })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            throw;
        }

        var log = await stdout + Environment.NewLine + await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "inspection.log"), log, deadline.Token);
        Assert.True(process.ExitCode == 0, log);
        using var report =
            JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "report.json"), deadline.Token));
        Assert.Equal(8, report.RootElement.GetProperty("poseChecks").GetInt32());
        Assert.True(report.RootElement.GetProperty("maxError").GetSingle() < 3e-6f);
    }

    private static ModelDocument CreateDocument(bool marked = true, bool animated = true)
    {
        // Generic is intentional: an explicit mathematical contract selects the
        // route, not a filename, source-kind guess, or a zero-scale heuristic.
        var document = new ModelDocument { Name = "joint_local", SourceKind = ModelSourceKind.Generic };
        var skeleton = new ModelSkeleton
        {
            Name = "skeleton",
            BindMode = marked ? ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind : ModelSkeletonBindMode.Standard
        };
        for (var bone = 0; bone < 4; bone++)
        {
            skeleton.Bones.Add(new ModelBone { Name = $"joint_{bone}", LocalTransform = Pose(bone, -1) });
        }

        document.Skeletons.Add(skeleton);
        document.Materials.Add(new RenderMaterial { Name = "unlit", BaseColor = Vector4.One, Unlit = true });
        var vertices = Enumerable.Range(0, 12).Select(i => new ModelVertex(LocalPosition(i),
            Vector3.UnitZ, Vector4.One, Vector2.Zero)).ToArray();
        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "primitive",
            MaterialIndex = 0,
            Vertices = vertices,
            // Final triangle has three equal raw coordinates and different joints.
            Indices = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 0, 3, 6],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences = Enumerable.Range(0, 12).Select(i => ModelBoneInfluences.Single(i / 3)).ToArray()
            }
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "node", MeshIndex = 0 });
        if (!animated)
        {
            return document;
        }

        var animation = new ModelAnimation { Name = "motion" };
        for (var bone = 0; bone < 4; bone++)
        {
            var transforms = Enumerable.Range(0, 3).Select(frame => PoseComponents(bone, frame)).ToArray();
            animation.Channels.Add(Channel(bone, ModelAnimationProperty.Translation, [0, 1 / 30f, 2 / 30f],
                transforms.SelectMany(p => new[] { p.T.X, p.T.Y, p.T.Z }).ToArray()));
            animation.Channels.Add(Channel(bone, ModelAnimationProperty.Rotation, [0, 1 / 30f, 2 / 30f],
                transforms.SelectMany(p => new[] { p.Q.X, p.Q.Y, p.Q.Z, p.Q.W }).ToArray()));
            animation.Channels.Add(Channel(bone, ModelAnimationProperty.Scale, [0, 1 / 30f, 2 / 30f],
                transforms.SelectMany(p => new[] { p.S.X, p.S.Y, p.S.Z }).ToArray()));
        }

        document.Animations.Add(animation);
        return document;
    }

    private static ModelPrimitive CopyPrimitive(ModelPrimitive p, ModelBoneInfluences[] influences)
    {
        return new ModelPrimitive
        {
            Name = p.Name,
            MaterialIndex = p.MaterialIndex,
            Vertices = p.Vertices,
            Indices = p.Indices,
            Skin = new ModelSkinBinding { SkeletonIndex = p.Skin!.SkeletonIndex, Influences = influences }
        };
    }

    private static void AddOrdinarySibling(ModelDocument document)
    {
        var skeleton = new ModelSkeleton { Name = "ordinary", RootTransform = Matrix4x4.CreateTranslation(20, 0, 0) };
        skeleton.Bones.Add(new ModelBone { Name = "joint_0" });
        document.Skeletons.Add(skeleton);
        var mesh = new ModelMesh { Name = "ordinary" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "ordinary",
            Vertices = document.Meshes[0].Primitives[0].Vertices[..3],
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 1,
                Influences = Enumerable.Repeat(ModelBoneInfluences.Single(0), 3).ToArray()
            }
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode
        { Name = "placed_ordinary", MeshIndex = 1, Transform = Matrix4x4.CreateScale(2) });
    }

    private static ModelBone ReplaceBone(ModelBone bone, int? parent = null,
        Matrix4x4? inverse = null, Matrix4x4? local = null)
    {
        return new ModelBone
        {
            Name = bone.Name,
            ParentIndex = parent ?? bone.ParentIndex,
            InverseBindMatrix = inverse ?? bone.InverseBindMatrix,
            LocalTransform = local ?? bone.LocalTransform
        };
    }

    private static ModelAnimationChannel Channel(int bone, ModelAnimationProperty property,
        float[] times, float[] values)
    {
        return new ModelAnimationChannel
        {
            SkeletonIndex = 0,
            BoneIndex = bone,
            Property = property,
            Times = times,
            Values = values
        };
    }

    private static Vector3 LocalPosition(int vertex)
    {
        return (vertex % 3) switch
        {
            0 => Vector3.Zero,
            1 => new Vector3(1, 0, 1),
            _ => new Vector3(0, 1, 1)
        };
    }

    private static (Vector3 S, Quaternion Q, Vector3 T) PoseComponents(int bone, int frame)
    {
        var delta = frame < 0 ? 0 : frame + 1;
        var scale = BindScales[bone];
        // An entirely collapsed bind becomes drawable; exact authored zeros in
        // the three planar bones remain zero at every key.
        if (bone == 3 && frame >= 0)
        {
            scale = new Vector3(.5f + delta * .1f, .8f, 1);
        }

        var rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(
            .17f * (bone + 1) + delta * .13f, -.23f + delta * .07f, .11f * bone - delta * .1f));
        return (scale, rotation, new Vector3(bone * 1.7f, bone * bone - 1, .5f * bone) +
                                 new Vector3(delta * .3f, delta * -.2f, delta * .1f));
    }

    private static Matrix4x4 Pose(int bone, int frame)
    {
        var (scale, rotation, translation) = PoseComponents(bone, frame);
        return Trs(scale, rotation, translation);
    }

    private static Matrix4x4 Trs(Vector3 s, Quaternion q, Vector3 t)
    {
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
    }

    private static float[][] ExpectedPositions(int frame)
    {
        return Enumerable.Range(0, 12).Select(i =>
        {
            var p = Vector3.Transform(LocalPosition(i), Pose(i / 3, frame));
            return new[] { p.X, -p.Z, p.Y };
        }).ToArray();
    }

    private static float[] ReadFloats(JsonElement element)
    {
        return element.EnumerateArray().Select(x => x.GetSingle()).ToArray();
    }

    private static float[] MatrixValues(Matrix4x4 m)
    {
        return
        [
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
        ];
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        Assert.True(MatrixValues(expected).Zip(MatrixValues(actual), (a, b) => MathF.Abs(a - b)).Max() < tolerance);
    }
}
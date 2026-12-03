// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsSkaterExportCommandTests(TestPaths paths)
{
    private static readonly (int Skeleton, int Draws)[] DownhillJamDrawCounts = [(0, 3), (1, 2)];

    [CorpusFact]
    public async Task UsSk8landListsTheSameTwelveProsFromFileAndFolder()
    {
        var rom = Cartridge();
        var direct = await Run(rom);
        var folder = await Run(Path.GetDirectoryName(rom)!);
        Assert.True(direct.Code == 0, direct.Error);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = direct.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(12, rows.Length);
        Assert.Equal(12, rows.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("hawk\tTony Hawk", rows);
        Assert.Contains("mullen\tRodney Mullen", rows);
    }

    [CorpusFact]
    public async Task DownhillJamListsSevenSkatersAndExportsTonysHeldSelection()
    {
        var rom = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)",
            "Tony Hawk's Downhill Jam (USA).nds");
        Assert.SkipWhen(rom is null, "The original Downhill Jam DS cartridge is unavailable.");
        var list = await Run(rom);
        Assert.True(list.Code == 0, list.Error);
        Assert.Equal([
                "hawk\tTony Hawk", "clifton\tContessa Clifton", "macduff\tLachlan MacDuff", "groznyy\tIvan Groznyy",
                "liu\tFei Liu", "darkslide\tDJ Darkslide", "segul\tAntonio Segul"
            ],
            list.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));

        Assert.True(NdsSkaterExportCommand.TryRun(rom, "Tony Hawk", TextWriter.Null, request =>
        {
            Assert.Equal("hawk", request.OutputStem);
            var document = new MeshModelParser().Parse(request);
            Assert.Equal(["body_skeleton", "board_skeleton"], document.Skeletons.Select(skeleton => skeleton.Name));
            Assert.Equal([18, 1], document.Skeletons.Select(skeleton => skeleton.Bones.Count));
            Assert.Contains(document.Textures, texture => texture.Name.StartsWith("body_tex_", StringComparison.Ordinal)
                                                        && texture.PngBytes is { Length: > 0 });
            Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0x8634B2E0u
                                                        && texture.PngBytes is { Length: > 0 });

            var selection = Assert.Single(document.Animations);
            Assert.Equal("Skater selection", selection.Name);
            Assert.Equal([0, 1], selection.NdsSelectionSamples.Select(part => part.SkeletonIndex));
            foreach (var part in selection.NdsSelectionSamples)
            {
                Assert.True(part.StaticGxNormals);
                Assert.All(part.JointSamples, samples =>
                {
                    // The 88-position selection clock holds the last of 87 physical samples.
                    Assert.Equal(88, samples.Length);
                    Assert.Equal(samples[86], samples[87]);
                });
                if (part.SkeletonIndex == 0)
                {
                    Assert.Contains(part.JointSamples, samples => samples[0] != samples[86]);
                }
            }

            var (bytes, triangles) = ModelExportService.BuildGlbBytes(document);
            Assert.True(triangles > 0);
            Assert.NotNull(bytes);
            using var glb = new MemoryStream(bytes, writable: false);
            var model = ModelRoot.ReadGLB(glb);
            AssertDownhillJamDrawBindings(document, model);
            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal("Skater selection", action.Name);
            Assert.NotEmpty(action.Channels);
            Assert.All(action.Channels, channel =>
            {
                var (interpolation, times) = channel.TargetNodePath switch
                {
                    PropertyPath.rotation => (channel.GetRotationSampler().InterpolationMode,
                        channel.GetRotationSampler().GetLinearKeys().Select(key => key.Key)),
                    PropertyPath.translation => (channel.GetTranslationSampler().InterpolationMode,
                        channel.GetTranslationSampler().GetLinearKeys().Select(key => key.Key)),
                    PropertyPath.scale => (channel.GetScaleSampler().InterpolationMode,
                        channel.GetScaleSampler().GetLinearKeys().Select(key => key.Key)),
                    _ => throw new InvalidDataException($"Unexpected skater selection channel {channel.TargetNodePath}.")
                };
                Assert.Equal(AnimationInterpolationMode.STEP, interpolation);
                Assert.Equal(Enumerable.Range(0, 88).Select(frame => frame / 30f), times);
            });
        }, TestContext.Current.CancellationToken));
    }

    private static void AssertDownhillJamDrawBindings(ModelDocument document, ModelRoot model)
    {
        // The three body draws share one authored rig, and the two board draws share another.
        var nativeDraws = document.Meshes.GroupBy(mesh =>
            Assert.IsType<ModelSkinBinding>(Assert.Single(mesh.Primitives).Skin).SkeletonIndex).OrderBy(group => group.Key).ToArray();
        Assert.Equal(DownhillJamDrawCounts, nativeDraws.Select(group => (group.Key, group.Count())));
        var exportedDraws = model.LogicalNodes.Where(node => node.Mesh is not null).ToArray();
        Assert.Equal(document.Meshes.Count, exportedDraws.Length);

        foreach (var group in nativeDraws)
        {
            var bones = document.Skeletons[group.Key].Bones;
            var draws = group.Select(mesh =>
            {
                var source = Assert.IsType<ModelSkinBinding>(Assert.Single(mesh.Primitives).Skin);
                var exported = Assert.IsType<Skin>(Assert.Single(exportedDraws, node => node.Mesh?.Name == mesh.Name).Skin);
                return (Source: source, Exported: exported);
            }).ToArray();
            Assert.All(draws, draw =>
            {
                Assert.Equal(bones.Count, draw.Exported.JointsCount);
                for (var index = 0; index < bones.Count; index++)
                {
                    var (joint, inverseBind) = draw.Exported.GetJoint(index);
                    var shared = draws[0].Exported.GetJoint(index);
                    Assert.Same(shared.Joint, joint);
                    Assert.Equal(bones[index].Name, joint.Name);
                    Assert.Equal(shared.InverseBindMatrix, inverseBind);
                    var expected = draw.Source.InverseBindMatrices?[index] ?? bones[index].InverseBindMatrix;
                    // SharpGLTF preserves the affine entries and writes the canonical homogeneous column.
                    expected.M14 = 0f;
                    expected.M24 = 0f;
                    expected.M34 = 0f;
                    expected.M44 = 1f;
                    Assert.Equal(expected, inverseBind);
                }
            });
        }
    }

    [CorpusFact]
    public async Task ProvingGroundListsFifteenStockSkatersAndKeepsTonysFourRigParts()
    {
        var rom = paths.FindSampleFile("Tony Hawk's Proving Ground (2007-10-15, DS - Final)",
            "Tony Hawk's Proving Ground (USA).nds");
        Assert.SkipWhen(rom is null, "The original Proving Ground DS cartridge is unavailable.");
        var list = await Run(rom);
        Assert.True(list.Code == 0, list.Error);
        var rows = list.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(15, rows.Length);
        Assert.Equal(15, rows.Select(row => row.Split('\t', 2)[0]).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("hawk\tTony Hawk", rows);
        Assert.Contains("rogers\tJereme Rogers", rows);
        Assert.Contains("sheckler\tRyan Sheckler", rows);

        Assert.True(NdsSkaterExportCommand.TryRun(rom, "hawk", TextWriter.Null, request =>
        {
            var document = new MeshModelParser().Parse(request);
            Assert.Equal(["head_skeleton", "torso_skeleton", "legs_skeleton", "board_skeleton"],
                document.Skeletons.Select(skeleton => skeleton.Name));
            Assert.Equal([1, 10, 10, 1], document.Skeletons.Select(skeleton => skeleton.Bones.Count));
            var selection = Assert.Single(document.Animations);
            Assert.Equal("Skater selection", selection.Name);
            Assert.Equal([0, 1, 2, 3], selection.NdsSelectionSamples.Select(part => part.SkeletonIndex));
            Assert.All(selection.NdsSelectionSamples, part =>
            {
                Assert.True(part.StaticGxNormals);
                Assert.Equal(Enumerable.Range(0, 88).Select(frame => frame / 30f), part.Times);
            });
        }, TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void SelectionResolvesTheRequestedProAndRetainsItsGeometry()
    {
        var rom = Cartridge();
        var token = TestContext.Current.CancellationToken;
        NdsCartridgeInputs.Run(inputs =>
        {
            var roster = Assert.IsType<NdsSkaterRoster>(NdsSkaterRoster.Open(rom, inputs, token));
            var actor = roster.Select("MULLEN");
            Assert.Equal("mullen", actor.Id);
            Assert.Equal("Rodney Mullen", actor.DisplayName);
            Assert.NotEqual(roster.Select("hawk").Source.EntryName, actor.Source.EntryName);
            using var geometry = actor.Source.OpenRead(token);
            Assert.NotEqual(-1, geometry.ReadByte());
            Assert.Throws<InvalidDataException>(() => roster.Select("missing"));
            return true;
        });
    }

    [CorpusFact]
    public async Task SelectedProsOriginalGeometryAndTexturesAreWrittenUnderTheRosterId()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-skater-");
        try
        {
            var result = await Run(Cartridge(), "ProTony", "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var path = Assert.Single(Directory.GetFiles(directory.FullName, "*.glb"));
            Assert.Equal("hawk.glb", Path.GetFileName(path));
            var model = ModelRoot.Load(path);
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("body_mesh_", StringComparison.Ordinal));
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("board_mesh_", StringComparison.Ordinal));
            // First GX normal after applying the authored vector matrix at bind, rotated into model space.
            CheckNormal("body_mesh_000", new Vector3(73, -326, -388));
            CheckNormal("board_mesh_000", new Vector3(-1, -507, 78));
            void CheckNormal(string meshName, Vector3 direction)
            {
                var mesh = Assert.Single(model.LogicalMeshes, item => item.Name == meshName);
                var normals = Assert.Single(mesh.Primitives).GetVertexAccessor("NORMAL").AsVector3Array();
                Assert.Contains(normals, normal => Vector3.Distance(normal, Vector3.Normalize(direction)) < 1e-5f);
            }
            Assert.NotEmpty(model.LogicalTextures);
            Assert.NotEmpty(model.LogicalSkins);
            var selection = Assert.Single(model.LogicalAnimations);
            Assert.Equal("Skater selection", selection.Name);
            CheckHeldSelectionPose(model, selection);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task IndexedSk8landClipPreservesTheRetailBodyAndBoardPoses()
    {
        var cartridge = Cartridge();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("nmt-ds-indexed-clip-");
        try
        {
            var list = await Run(cartridge, "song", "--list-nds-animations", "-o", directory.FullName);
            Assert.True(list.Code == 0, list.Error);
            Assert.Equal(Enumerable.Range(0, 225).Where(index => index != 140)
                    .Select(index => index.ToString(CultureInfo.InvariantCulture)),
                list.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Empty(directory.GetFileSystemInfos());

            var export = await Run(cartridge, "hawk", "--nds-animation", "7", "-o", directory.FullName);
            Assert.True(export.Code == 0, export.Error);
            var file = Assert.Single(directory.GetFiles());
            Assert.Equal("hawk_clip_007.glb", file.Name);
            var model = ModelRoot.Load(file.FullName);
            var clip = Assert.Single(model.LogicalAnimations);
            Assert.Equal("Sk8land clip 7", clip.Name);
            NdsCartridgeInputs.Run(inputs =>
            {
                var actor = Assert.IsType<NdsSkaterRoster>(NdsSkaterRoster.Open(cartridge, inputs, token)).Select("hawk");
                CheckIndexedPose(model, clip, actor.Source, "body");
                CheckIndexedPose(model, clip, actor.BoardSource, "board");
                return true;
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusTheory]
    [InlineData("-1")]
    [InlineData("225")]
    public async Task InvalidSk8landClipDoesNotPublish(string index)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-invalid-clip-");
        try
        {
            var result = await Run(Cartridge(), "hawk", "--nds-animation", index, "-o", directory.FullName);
            Assert.Equal(1, result.Code);
            Assert.Empty(directory.GetFileSystemInfos());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckIndexedPose(ModelRoot model, Animation clip, ArchiveAssetSource source, string part)
    {
        var data = source.ReadBytes();
        Assert.True(NdsGeometryFile.TryParseValidated(data, out var geometry));
        Assert.True(NdsModelCompanions.TryReadSetIds(source, out var set, out var piece));
        var clipBytes = source.TryReadCompanion(NdsModelSet.ClipName(set, piece, 7)[2..]);
        Assert.NotNull(clipBytes);
        Assert.True(NdsAnimationFile.TryParse(clipBytes, out var authored));

        var node = Assert.Single(model.LogicalNodes, candidate => candidate.Mesh?.Name == $"{part}_mesh_000");
        var skin = Assert.IsType<Skin>(node.Skin);
        var joints = Enumerable.Range(0, skin.JointsCount).Select(skin.GetJoint).Select(pair => pair.Joint).ToHashSet();
        var rotation = clip.Channels.Where(channel => channel.TargetNodePath == PropertyPath.rotation &&
            joints.Contains(channel.TargetNode)).ToArray();
        Assert.NotEmpty(rotation);
        foreach (var channel in rotation)
        {
            var sampler = channel.GetRotationSampler();
            Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
            Assert.Equal(Enumerable.Range(0, 57).Select(frame => frame / 30f), sampler.GetLinearKeys().Select(key => key.Key));
        }

        var primitive = Assert.Single(node.Mesh!.Primitives);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var jointIndices = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
        var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
        var drawing = new NdsAnimatedDrawing(data, geometry);
        foreach (var frame in new[] { 0, 28, 56 })
        {
            var expected = drawing.ReadPose(authored, frame).Groups.First(group => group.Indices.Count > 0).Vertices;
            foreach (var index in new[] { 0, positions.Count / 2, positions.Count - 1 })
            {
                Assert.Equal(Vector4.UnitX, weights[index]);
                var (joint, inverseBind) = skin.GetJoint((int)jointIndices[index].X);
                var actual = Vector3.Transform(positions[index], inverseBind * joint.GetWorldMatrix(clip, frame / 30f));
                Assert.Contains(expected, vertex => Vector3.Distance(actual,
                    new Vector3(vertex.Position.X, vertex.Position.Z, -vertex.Position.Y)) < .001f);
            }
        }
    }

    private static void CheckHeldSelectionPose(ModelRoot model, Animation selection)
    {
        Assert.All(selection.Channels, channel => Assert.Equal(AnimationInterpolationMode.STEP, channel.TargetNodePath switch
        {
            PropertyPath.rotation => channel.GetRotationSampler().InterpolationMode,
            PropertyPath.translation => channel.GetTranslationSampler().InterpolationMode,
            PropertyPath.scale => channel.GetScaleSampler().InterpolationMode,
            _ => throw new InvalidDataException($"Unexpected skater selection channel {channel.TargetNodePath}.")
        }));

        // Retail head corner bound to joint 11. The GX pose changes visibly from frame 40 to 41.
        var head = Assert.Single(model.LogicalNodes, node => node.Mesh?.Name == "body_mesh_002");
        var primitive = Assert.Single(head.Mesh!.Primitives);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var bind = new Vector3(0.13862184f, 2.08967376f, 0.09967037f);
        var index = Assert.Single(Enumerable.Range(0, positions.Count), i => Vector3.Distance(positions[i], bind) < 1e-6f);
        Assert.Equal(Vector4.UnitX, primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array()[index]);
        var jointIndex = (int)primitive.GetVertexAccessor("JOINTS_0").AsVector4Array()[index].X;
        var (joint, inverseBind) = head.Skin!.GetJoint(jointIndex);
        Vector3 Position(float frame) => Vector3.Transform(positions[index], inverseBind * joint.GetWorldMatrix(selection, frame / 30f));

        var frame40 = Position(40f);
        Assert.InRange(Vector3.Distance(frame40, new Vector3(0.2649383f, 2.0919516f, 0.3385269f)), 0f, .001f);
        Assert.Equal(frame40, Position(40.5f));
        Assert.InRange(Vector3.Distance(Position(41f), new Vector3(0.2613243f, 2.0865468f, 0.2944078f)), 0f, .001f);
    }

    [Fact]
    public void FolderContainingOnlyAnUnrelatedRomFallsThroughToExistingRosterHandlers()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-skater-fallback-");
        try
        {
            File.WriteAllBytes(Path.Combine(directory.FullName, "unrelated.nds"), []);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.False(NdsSkaterExportCommand.TryRun(directory.FullName, null, output,
                _ => Assert.Fail("Unrelated cartridge reached the writer."), TestContext.Current.CancellationToken));
            Assert.Empty(output.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task DirectBlendWritesTheNonrigidSelectionRig()
    {
        // These pairs meet at the same shirt vertex. Each pair has one lighting direction
        // in the retail GX display list, even though its corners belong to separate faces.
        const string check = """
            import bpy, math
            from mathutils import Vector

            for frame, corners, normal in (
                (0, (176, 230), (-0.602050, -0.519952, 0.605959)),
                (43, (173, 469), (-0.171832, -0.982178, 0.076153)),
            ):
                bpy.context.scene.frame_set(frame)
                torso = bpy.data.objects['body_mesh_001'].evaluated_get(bpy.context.evaluated_depsgraph_get())
                transform = torso.matrix_world.to_3x3().inverted().transposed()
                for corner in corners:
                    actual = transform @ torso.data.corner_normals[corner].vector
                    error = math.degrees(actual.angle(Vector(normal)))
                    assert error < 0.5, f"Frame {frame}, shirt corner {corner}: {error:.2f} degrees from GX"
            """;
        await ExportAndCheckBlend(Cartridge(), check);
    }

    [CorpusFact]
    public async Task DownhillJamBlendRetainsAuthoredNormalsWhileTheBodyMoves()
    {
        var rom = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)",
            "Tony Hawk's Downhill Jam (USA).nds");
        Assert.SkipWhen(rom is null, "The original Downhill Jam DS cartridge is unavailable.");
        const string check = """
            import bpy, math

            meshes = []
            armatures = []
            for prefix, count in (("body_mesh_", 18), ("board_mesh_", 1)):
                parts = [obj for obj in bpy.data.objects if obj.type == 'MESH' and obj.name.startswith(prefix)]
                assert parts, f"Missing {prefix} geometry"
                rig = parts[0].find_armature()
                assert rig is not None and all(obj.find_armature() == rig for obj in parts)
                assert sum(not bone.hide for bone in rig.data.bones) == count, f"Wrong control count for {prefix}"
                armatures.append(rig)
                meshes.extend(parts)
            assert armatures[0] != armatures[1], "The board needs its own editable rig"

            rest_positions = {}
            body_moved = False
            for frame in (0, 43, 86, 87):
                bpy.context.scene.frame_set(frame)
                depsgraph = bpy.context.evaluated_depsgraph_get()
                for obj in meshes:
                    source = obj.data.attributes["mt_source_normal"].data
                    posed = obj.evaluated_get(depsgraph).data
                    assert len(posed.corner_normals) == len(source) and len(source) > 0, obj.name
                    for index, (corner, authored) in enumerate(zip(posed.corner_normals, source)):
                        error = math.degrees(corner.vector.angle(authored.vector, math.pi))
                        assert error < 0.5, f"{obj.name} frame {frame} corner {index}: {error:.2f} degrees from GX"
                    if obj.name.startswith("body_mesh_"):
                        if frame == 0:
                            rest_positions[obj.name] = [vertex.co.copy() for vertex in posed.vertices]
                        else:
                            reference = rest_positions[obj.name]
                            assert len(posed.vertices) == len(reference), obj.name
                            body_moved |= any((vertex.co - origin).length_squared > 1e-6
                                              for vertex, origin in zip(posed.vertices, reference))
            assert body_moved, "The saved selection action must deform the body"
            """;
        await ExportAndCheckBlend(rom, check);
    }

    private async Task ExportAndCheckBlend(string rom, string check)
    {
        var blender = BlenderLocator.Resolve(null, out var reason);
        Assert.SkipWhen(blender is null, reason ?? "Blender is unavailable.");
        var outputRoot = paths.TestOutputDir ?? Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var directory = Directory.CreateDirectory(Path.Combine(outputRoot, $"nmt-ds-selection-blend-{Guid.NewGuid():N}"));
        try
        {
            var result = await Run(rom, "hawk", "--format", "blend", "-o", directory.FullName);
            Assert.True(result.Code == 0, result.Error);
            var output = Assert.Single(directory.GetFiles("*.blend"));
            Assert.Equal("hawk.blend", output.Name);
            await CheckSavedBlend(blender, output.FullName, check);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckSavedBlend(string blender, string blendPath, string check)
    {
        var start = new ProcessStartInfo(blender)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in new[] { "--background", blendPath, "-t", "1", "--python-exit-code", "1", "--python-expr", check })
        {
            start.ArgumentList.Add(argument);
        }
        var options = new MediaProcessOptions(maximumStandardOutputBytes: 64 * 1024, diagnosticName: "DS posed normal check")
        {
            ExecutionLimits = new MediaProcessExecutionLimits(TimeSpan.FromMinutes(1))
        };
        var result = await MediaProcessRunner.RunAsync(start, options, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError + Environment.NewLine +
            System.Text.Encoding.UTF8.GetString(result.StandardOutput.Span));
    }

    private string Cartridge()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "The original DS cartridge is unavailable.");
        return path;
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = error, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}

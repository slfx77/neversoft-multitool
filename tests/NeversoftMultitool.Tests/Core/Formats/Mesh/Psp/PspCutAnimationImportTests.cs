using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

/// <summary>
///     Bounded end-to-end import checks over two physical Remix CUTs. These
///     exercise request authentication, geometry, skeleton and portable channels
///     without creating GLBs or substituting equal-sized animation/source rigs.
/// </summary>
public sealed class PspCutAnimationImportTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Theory]
    [InlineData(0xB2B6F5AEu, 0)]
    [InlineData(0xB2B6F5AFu, 1)]
    public async Task RealBodyAndHeadDescriptorsAgreeInBrowserAndCpu(uint skinKey, int segment)
    {
        var node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(path => Path.Combine(path, OperatingSystem.IsWindows() ? "node.exe" : "node"))
            .FirstOrDefault(File.Exists);
        Assert.SkipWhen(node == null, "Node.js unavailable");
        using var fixture = Open("at_peachsceneprt1.cut.psp", skinKey);
        var document = new MeshModelParser().Parse(Request(fixture, indices: [segment]));
        var native = Assert.IsType<PspNativePoseAnimation>(Assert.Single(document.Animations).NativePspPose);
        var duration = native.EndTime - native.StartTime;
        double[] times =
        [
            0, MathF.BitIncrement(0), .1234567890123, duration / 4.0,
            duration / 2.0, 63 / 60f, MathF.BitDecrement(63 / 60f), MathF.BitIncrement(63 / 60f),
            MathF.BitDecrement(duration), duration, duration + 1
        ];
        var root = Directory.GetParent(paths.SampleBuildsDir!)!.Parent!.FullName;
        var output = Path.Combine(root, "TestOutput", "psp-native-cross-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var payload = Path.Combine(output, "poses.json");
        var script = Path.Combine(output, "compare.mjs");
        var cases = times.Select(time => new
        {
            time,
            matrices = native.Evaluate(time).Select(m => new[]
            {
                m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
            }).ToArray()
        }).ToArray();
        await File.WriteAllTextAsync(payload, JsonSerializer.Serialize(new
        {
            descriptor = native.ToJson(Enumerable.Range(0, native.BoneCount).ToArray()),
            cases
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
        }), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(script, """
                                             import fs from 'node:fs';
                                             import assert from 'node:assert/strict';
                                             const api = await import('data:text/javascript;base64,'+fs.readFileSync(process.argv[2]).toString('base64'));
                                             const data = JSON.parse(fs.readFileSync(process.argv[3],'utf8'));
                                             const pose = api.validatePspNativePose(data.descriptor,data.descriptor.nodes.length);
                                             let maximum=0, values=0;
                                             for(const c of data.cases) {
                                               const result=api.evaluatePspNativePose(pose,c.time);
                                               for(let b=0;b<result.length;b++) for(let i=0;i<16;i++) {
                                                 const delta=Math.abs(result[b][i]-Math.fround(c.matrices[b][i]));
                                                 maximum=Math.max(maximum,delta); values++;
                                                 // Matrix products may associate differently on SIMD/VFPU; the
                                                 // scalar source-key clock/interpolation remains explicit f32.
                                                 assert.ok(delta <= (i>=12 && i<15 ? .004 : .00001), `${c.time} bone${b}[${i}]: ${delta}`);
                                               }
                                             }
                                             console.log(JSON.stringify({cases:data.cases.length,values,maximum}));
                                             """, TestContext.Current.CancellationToken);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(node)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        foreach (var argument in new[]
                 {
                     script,
                     Path.Combine(root, "src", "NeversoftMultitool", "Assets", "psp-native-pose.js"), payload
                 })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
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

            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(cleanup.Token);
            await Task.WhenAll(stdout, stderr).WaitAsync(cleanup.Token);
            throw;
        }

        var log = await stdout + await stderr;
        await File.WriteAllTextAsync(Path.Combine(output, "node.log"), log, CancellationToken.None);
        Assert.True(process.ExitCode == 0, log);
    }

    [Theory]
    [InlineData(0xB2B6F5AEu, 0)]
    [InlineData(0xB2B6F5AFu, 1)]
    public void NativePoseSurvivesExportAndDrivesActualCpuSkinning(uint skinKey, int segment)
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", skinKey);
        var document = new MeshModelParser().Parse(Request(fixture, indices: [segment]));
        var source = Assert.Single(document.Animations);
        var native = Assert.IsType<PspNativePoseAnimation>(source.NativePspPose);
        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes);
        var model = ModelRoot.ReadGLB(stream);
        var animation = Assert.Single(model.LogicalAnimations);
        var json = animation.Extras![PspNativePoseAnimation.MetadataKey];
        var exported = PspNativePoseAnimation.FromJson(json, model.LogicalNodes.Count, out var nodes);
        Assert.Equal(native.Evaluate(0), exported.Evaluate(0));
        var locals = native.Evaluate(0);
        for (var bone = 0; bone < locals.Length; bone++)
        {
            if (native.Parents[bone] >= 0)
            {
                locals[bone] *= locals[native.Parents[bone]];
            }

            Assert.All(model.LogicalSkins, skin => Assert.Equal(nodes[bone], skin.GetJoint(bone).Joint.LogicalIndex));
        }

        var rendered = GlbModelLoader.Load(model, animation, 0);
        var submeshIndex = 0;
        foreach (var node in model.LogicalNodes.Where(node => node.Mesh != null))
        {
            foreach (var primitive in node.Mesh!.Primitives)
            {
                var submesh = rendered.Submeshes[submeshIndex++];
                var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
                var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
                var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
                for (var vertex = 0; vertex < positions.Count; vertex++)
                {
                    var js = joints[vertex];
                    var ws = weights[vertex];
                    var expected = Vector3.Zero;
                    for (var lane = 0; lane < 4; lane++)
                    {
                        var bone = (int)js[lane];
                        if (ws[lane] > 0)
                        {
                            expected += Vector3.Transform(positions[vertex],
                            fixture.Rig.Bones[bone].InverseBindMatrix * locals[bone]) * ws[lane];
                        }
                    }

                    var actual = new Vector3(submesh.Positions[3 * vertex], submesh.Positions[3 * vertex + 1],
                        submesh.Positions[3 * vertex + 2]);
                    Assert.InRange(Vector3.Distance(expected, actual), 0, .004f);
                }
            }
        }

        Assert.Equal(rendered.Submeshes.Count, submeshIndex);
        // No persistent scene mutation: bind and portable clips remain usable.
        var bind = GlbModelLoader.Load(model, null, 0);
        animation.Extras = null;
        var portable = GlbModelLoader.Load(model, animation, 0);
        Assert.Equal(bind.Submeshes.Count, portable.Submeshes.Count);
        Assert.Contains(rendered.Submeshes.Zip(portable.Submeshes), pair =>
            pair.First.Positions.Zip(pair.Second.Positions)
                .Any(values => Math.Abs(values.First - values.Second) > .01f));
        animation.Extras = new JsonObject
        {
            [PspNativePoseAnimation.MetadataKey] = null
        };
        Assert.Throws<InvalidDataException>(() => GlbModelLoader.Load(model, animation, 0));
        var mismatched = native.ToJson(nodes);
        // In-range unique nodes still must represent the exact authored hierarchy.
        (nodes[0], nodes[1]) = (nodes[1], nodes[0]);
        mismatched["nodes"] = new JsonArray(
            nodes.Select(index => (JsonNode?)JsonValue.Create(index)).ToArray());
        animation.Extras = new JsonObject
        {
            [PspNativePoseAnimation.MetadataKey] = mismatched
        };
        Assert.Throws<InvalidDataException>(() => GlbModelLoader.Load(model, animation, 0));

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "native.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package);
        using var manifest = new StreamReader(archive.GetEntry("manifest.json")!.Open());
        var manifestJson = JsonNode.Parse(manifest.ReadToEnd())!;
        var retained = manifestJson["Animations"]![0]!;
        Assert.Equal(0, retained["NativePspSkeletonIndex"]!.GetValue<int>());
        var blendPose = PspNativePoseAnimation.FromJson(retained["NativePspPose"], native.BoneCount, out var slots);
        Assert.Equal(Enumerable.Range(0, native.BoneCount), slots);
        Assert.Equal(native.Evaluate(0), blendPose.Evaluate(0));
    }

    [Fact]
    public void PeachBody_AllElevenOwnedSegmentsKeepTheStaticGeometryAndCompleteRig()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AE);
        var parser = new MeshModelParser();
        var baseline = parser.Parse(Request(fixture));
        Assert.Empty(baseline.Animations);
        // No caller-supplied rig: the final import boundary must independently
        // recover and authenticate the physical CUT's authored skeleton.
        var animated = parser.Parse(Request(fixture, true, omitPreparedRig: true));
        Assert.Equal(11, animated.Animations.Count);
        Assert.Equal(50, Assert.Single(animated.Skeletons).Bones.Count);
        AssertGeometryAndRigEqual(baseline, animated);
        for (var index = 0; index < animated.Animations.Count; index++)
        {
            var segment = fixture.Map.Segments[index];
            Assert.Equal($"fixture_segment_{index:D2}", animated.Animations[index].Name);
            AssertCompleteLocalChannels(animated.Animations[index], 50,
                segment.EndTime - segment.StartTime);
        }
    }

    [Fact]
    public void PeachHead_SelectedSecondSegmentFollowsParentNeckAndRetainsItsOwnBoneKeys()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AF);
        var parser = new MeshModelParser();
        var baseline = parser.Parse(Request(fixture));
        var animated = parser.Parse(Request(fixture, indices: [1, 1]));
        var animation = Assert.Single(animated.Animations);
        Assert.Equal("fixture_segment_01", animation.Name);
        Assert.Equal(25, Assert.Single(animated.Skeletons).Bones.Count);
        AssertGeometryAndRigEqual(baseline, animated);
        var segment = fixture.Map.Segments[1];
        Assert.InRange(segment.StartTime, 1.79999f, 1.80001f);
        Assert.InRange(segment.EndTime, 3.96666f, 3.96668f);
        AssertCompleteLocalChannels(animation, 25, segment.EndTime - segment.StartTime);

        // The independent raw/ELF proof test pins head B2B6F5B9's first Q at
        // file-relative 0x88: timestamp 108 followed by compact XYZ bytes 3,0,0.
        // /64 and the established IR conjugation produce X=-3/64, not a bind
        // rotation or a scalar lookup. Bone 0 has NO skeletal Q bytes, but its
        // exported root must now include the parent's animated neck and OBA
        // world transform. That placement must not spill onto bone 1.
        var source = ReadPoseSources(fixture, 1, 0xB2B6F5AE);
        Assert.Empty(source.Animation.BoneTracks[0].RotationKeys);
        var expectedRoot = SourceGlobalMatrices(source, fixture.Rig, segment.StartTime)[0];
        var actualRoot = PortableLocalMatrix(animation, 0, 0);
        AssertRigidPoseNear(expectedRoot, actualRoot, 0.00001f, 0.002f);
        Assert.True(actualRoot.Translation.Length() > 1000);
        var bone1Rotation = Channel(animation, 1, ModelAnimationProperty.Rotation);
        Assert.InRange(bone1Rotation.Values[0], -3f / 64f - 1e-6f, -3f / 64f + 1e-6f);
        Assert.InRange(Math.Abs(bone1Rotation.Values[1]), 0, 1e-6f);
        Assert.InRange(Math.Abs(bone1Rotation.Values[2]), 0, 1e-6f);
        Assert.True(bone1Rotation.Values[3] > 0);
    }

    [Fact]
    public void PeachBody_FirstFrameKeepsRawSkeletalKeysAndAddsTheNamedActorWorldTrack()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AE);
        var clip = Assert.Single(fixture.Map.Clips, candidate =>
            candidate.Owner.SkinNameChecksum == 0xB2B6F5AE && candidate.Segment.Index == 0);
        var bytes = fixture.Backend.ReadEntryBytes(clip.Entry);
        Assert.Equal(39856L, clip.Entry.Offset);
        Assert.Equal(2444, bytes.Length);
        Assert.Equal("77B6799E852DCEAD98198AC966F01F9DCFC85655C20618E210BDD90EC4C5F04E",
            Convert.ToHexString(SHA256.HashData(bytes)));
        // Independent raw packet witness: frame 0, signed compact XYZ
        // (-36,-51,9)/64; the parser's IR conjugates XYZ. T is literal /32,
        // not a bind-pose delta. The root has no Q and a literal zero T.
        Assert.Equal("0000DCCD09", Convert.ToHexString(bytes.AsSpan(0xEC, 5)));
        Assert.Equal("40E0FF0E0AE306", Convert.ToHexString(bytes.AsSpan(0x4A7, 7)));
        var animation = Assert.Single(new MeshModelParser().Parse(Request(fixture, indices: [0])).Animations);
        var bodyQ = new Quaternion(36f / 64, 51f / 64, -9f / 64,
            MathF.Sqrt(1 - (36f * 36 + 51f * 51 + 9f * 9) / 4096));
        AssertQuaternionNear(bodyQ, PortableRotation(Channel(animation, 1,
            ModelAnimationProperty.Rotation), 0), 0.000001f);
        AssertVectorNear(new Vector3(-1, 80.4375f, 55.09375f),
            PortableTranslation(Channel(animation, 1, ModelAnimationProperty.Translation), 0), 0.000001f);

        // Physical OBA segment 0, ObjectName B2B6F5AE is track 6, not skeletal
        // root ordinal 0. Its first float Q/T packets are at 0x1178/0x2A18.
        var oba = Assert.Single(fixture.Backend.Entries, entry => entry.Crc == 0
                                                                  && entry.Name.EndsWith(".oba",
                                                                      StringComparison.OrdinalIgnoreCase));
        var objectBytes = fixture.Backend.ReadEntryBytes(oba);
        Assert.Equal(4584L, oba.Offset);
        Assert.Equal("00000000D337F73EC93E043FC93E043F",
            Convert.ToHexString(objectBytes.AsSpan(0x1178, 16)));
        Assert.Equal("000000001E45FFC5CCCC58C3A3907045",
            Convert.ToHexString(objectBytes.AsSpan(0x2A18, 16)));
        var x = 0.48284777998924255f;
        var yz = 0.5165830254554749f;
        var worldQ = new Quaternion(-x, -yz, -yz, MathF.Sqrt(1 - x * x - 2 * yz * yz));
        AssertQuaternionNear(worldQ, PortableRotation(Channel(animation, 0,
            ModelAnimationProperty.Rotation), 0), 0.000001f);
        AssertVectorNear(new Vector3(-8168.6396484375f, -216.79998779296875f, 3849.039794921875f),
            PortableTranslation(Channel(animation, 0, ModelAnimationProperty.Translation), 0), 0.001f);
    }

    [Theory]
    [InlineData("at_peachsceneprt1.cut.psp", 0xB2B6F5AEu, 0, 0u)]
    [InlineData("at_peachsceneprt1.cut.psp", 0xB2B6F5AFu, 1, 0xB2B6F5AEu)]
    [InlineData("au_5.cut.psp", 0xB2B6F5AEu, 0, 0u)]
    [InlineData("au_5.cut.psp", 0xB2B6F5AFu, 1, 0xB2B6F5AEu)]
    public void PortableChannelsAndWeightedVerticesFollowIndependentNormalizedReferenceSamples(
        string cut, uint skinKey, int segmentIndex, uint parentBodyKey)
    {
        using var fixture = Open(cut, skinKey);
        var document = new MeshModelParser().Parse(Request(fixture, indices: [segmentIndex]));
        var animation = Assert.Single(document.Animations);
        var source = ReadPoseSources(fixture, segmentIndex, parentBodyKey);
        var segment = fixture.Map.Segments[segmentIndex];
        var duration = segment.EndTime - segment.StartTime;
        var vertices = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .Where(primitive => primitive.Skin != null)
            .SelectMany(primitive => primitive.Vertices.Select((vertex, index) =>
                (vertex.Position, Influence: primitive.Skin!.Influences[index]))).ToArray();
        Assert.True(vertices.Length > 256);

        // This oracle never calls the placement composer, catalog rebasing, or
        // its samplers. Raw global SKA/OBA tracks are evaluated by independent
        // shortest-path NLERP + linear T; portable LINEAR channels use SLERP.
        // This reference normalizes exact endpoints, as the portable Q/T path
        // does. The native endpoint-copy branch can retain non-unit keys and
        // is a separate, unresolved affine-motion fidelity boundary; this is
        // not an all-time native-matrix equivalence assertion.
        // Parent-first global traversal differs from the composer's neck-chain
        // accumulation. Check dense non-key samples, not just bake endpoints.
        for (var sample = 0; sample <= 96; sample++)
        {
            var localTime = duration * sample / 96;
            var globalTime = segment.StartTime + localTime;
            var expected = SourceGlobalMatrices(source, fixture.Rig, globalTime);
            var actual = GlobalMatrices(fixture.Rig,
                bone => PortableLocalMatrix(animation, bone, localTime));
            for (var bone = 0; bone < expected.Length; bone++)
            {
                var expectedLocal = SourceLocalMatrix(source.Animation.BoneTracks[bone], globalTime);
                if (bone == 0)
                {
                    expectedLocal = expected[0];
                }

                AssertRigidPoseNear(expectedLocal, PortableLocalMatrix(animation, bone, localTime),
                    0.00013f, 0.005f);
                // Hierarchy propagation can accumulate the bounded local
                // approximation; 0.06 native units is below 1/16 unit.
                AssertRigidPoseNear(expected[bone], actual[bone], 0.0015f, 0.06f);
            }

            for (var index = 0; index < vertices.Length; index += Math.Max(1, vertices.Length / 256))
            {
                var vertex = vertices[index];
                AssertVectorNear(SkinPoint(vertex.Position, vertex.Influence, fixture.Rig, expected),
                    SkinPoint(vertex.Position, vertex.Influence, fixture.Rig, actual), 0.06f);
            }
        }
    }

    [Fact]
    public void Megabeast_PortableAnimationResetsNeutralScaleInTheActualGlbJointTransforms()
    {
        using var fixture = Open("ja_voltraman.cut.psp", 0x72D43C57);
        Assert.Contains(fixture.Rig.Bones, bone => Math.Abs(bone.LocalRotation.LengthSquared() - 1) > 0.001f);
        var clip = fixture.Map.Clips.Where(candidate => candidate.Owner.SkinNameChecksum == 0x72D43C57)
            .OrderBy(candidate => candidate.Segment.Index).First();
        var document = new MeshModelParser().Parse(Request(fixture, indices: [clip.Segment.Index]));
        var portable = Assert.Single(document.Animations);
        AssertCompleteLocalChannels(portable, 52, clip.Segment.EndTime - clip.Segment.StartTime);
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        Assert.True(triangles > 0);
        using var stream = new MemoryStream(bytes, false);
        var glb = ModelRoot.ReadGLB(stream);
        var animation = Assert.Single(glb.LogicalAnimations);
        Assert.NotEmpty(glb.LogicalSkins);
        var skin = glb.LogicalSkins[0];
        Assert.Equal(52, skin.JointsCount);
        // Each source draw group can publish a skin referencing the same
        // joint tree. Validate every binding, then sample that tree once.
        Assert.All(glb.LogicalSkins, candidate =>
        {
            Assert.Equal(skin.JointsCount, candidate.JointsCount);
            for (var bone = 0; bone < skin.JointsCount; bone++)
            {
                Assert.Equal(skin.GetJoint(bone), candidate.GetJoint(bone));
            }
        });
        var source = ReadPoseSources(fixture, clip.Segment.Index);
        for (var sample = 0; sample <= 32; sample++)
        {
            var time = (clip.Segment.EndTime - clip.Segment.StartTime) * sample / 32;
            var expected = SourceGlobalMatrices(source, fixture.Rig, clip.Segment.StartTime + time);
            for (var bone = 0; bone < skin.JointsCount; bone++)
            {
                var (node, inverse) = skin.GetJoint(bone);
                Assert.Equal(fixture.Rig.Bones[bone].InverseBindMatrix, inverse);
                var actual = GlbModelLoader.EvaluateAnimatedWorldMatrixForTesting(node, animation, time);
                AssertRigidPoseNear(expected[bone], actual, 0.0015f, 0.06f);
            }
        }
    }

    [Fact]
    public void Au5B_MissingFirstSlotDoesNotPreventSelectingAnOwnedLaterSegment()
    {
        using var fixture = Open("au_5_b.cut.psp", 0x5E9F5D28);
        var owned = fixture.Map.Clips.Where(clip =>
            PspCutAnimationCatalog.MatchesSkin(fixture.Source, clip.Owner)).ToArray();
        Assert.NotEmpty(owned);
        Assert.DoesNotContain(owned, clip => clip.Segment.Index == 0);
        var later = owned.OrderBy(clip => clip.Segment.Index).First();
        Assert.True(later.Segment.Index > 0);
        Assert.Equal(unchecked(0x5E9F5D28u + 10u * (uint)later.Segment.Index), later.Entry.Crc);
        var parser = new MeshModelParser();
        var baseline = parser.Parse(Request(fixture));
        var missing = parser.Parse(Request(fixture, indices: [0]));
        Assert.Empty(missing.Animations); // absent means absent, never another object's first clip
        AssertGeometryAndRigEqual(baseline, missing);
        var animated = parser.Parse(Request(fixture, indices: [0, later.Segment.Index]));
        var animation = Assert.Single(animated.Animations);
        Assert.Equal($"fixture_segment_{later.Segment.Index:D2}", animation.Name);
        AssertGeometryAndRigEqual(baseline, animated);
        AssertCompleteLocalChannels(animation, fixture.Rig.Bones.Length,
            later.Segment.EndTime - later.Segment.StartTime);
    }

    [Fact]
    public void StaticRequest_NullAndEmptySelectionsKeepExistingRigidAndExplicitRigOutputs()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AF);
        var parser = new MeshModelParser();
        var rigid = parser.Parse(Request(fixture, omitPreparedRig: true));
        var emptyRigid = parser.Parse(Request(fixture, indices: [], omitPreparedRig: true));
        Assert.Empty(rigid.Animations);
        Assert.Empty(emptyRigid.Animations);
        Assert.Empty(rigid.Skeletons);
        AssertGeometryAndRigEqual(rigid, emptyRigid);
        var skinned = parser.Parse(Request(fixture));
        var emptySkinned = parser.Parse(Request(fixture, indices: []));
        Assert.Empty(skinned.Animations);
        Assert.Empty(emptySkinned.Animations);
        Assert.Equal(25, Assert.Single(skinned.Skeletons).Bones.Count);
        AssertGeometryAndRigEqual(skinned, emptySkinned);
    }

    [Fact]
    public void FinalImportBoundary_RejectsChangedRigManualOverridesAndScale()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AF);
        var changedBones = fixture.Rig.Bones.ToArray();
        var original = changedBones[0];
        changedBones[0] = new Ps2Bone
        {
            NameChecksum = original.NameChecksum,
            ParentChecksum = original.ParentChecksum,
            FlipChecksum = original.FlipChecksum,
            ParentIndex = original.ParentIndex,
            LocalRotation = original.LocalRotation,
            LocalTranslation = original.LocalTranslation + Vector3.UnitX,
            InverseBindMatrix = original.InverseBindMatrix
        };
        var changedRig = new Ps2Skeleton
        {
            Version = fixture.Rig.Version,
            Flags = fixture.Rig.Flags,
            Bones = changedBones
        };
        var parser = new MeshModelParser();
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], preparedRig: changedRig)));
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], rigName: "manual.ske.psp")));
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], skeletonPath: "manual.ske.psp")));
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], scale: 2f)));
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], externalAnimations:
                [("external", new SkaAnimation { Version = 1, Flags = 0, Duration = 0, BoneTracks = [] })])));
    }

    [Fact]
    public void FinalImportBoundary_RejectsForeignEntryAndOutOfDomainSegmentIndices()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AF);
        using var otherHandle = Open("at_peachsceneprt1.cut.psp", 0xB2B6F5AF);
        Assert.NotSame(fixture.Source.Entry, otherHandle.Source.Entry);
        // Even another handle to the same path cannot donate an ArchiveEntry to
        // this backend. Equal checksums/offsets/sizes do not establish identity.
        var foreign = new ArchiveAssetSource(fixture.Backend, otherHandle.Source.Entry);
        var parser = new MeshModelParser();
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [1], source: foreign)));
        Assert.Throws<InvalidDataException>(() => parser.Parse(Request(fixture, indices: [-1])));
        Assert.Throws<InvalidDataException>(() => parser.Parse(
            Request(fixture, indices: [fixture.Map.Segments.Count])));
    }

    private Fixture Open(string fileName, uint skinKey)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, Build,
            "PSP_GAME", "USRDIR", "datap", "cutscenes", fileName);
        Assert.SkipWhen(!File.Exists(path), "Physical Remix CUT fixture unavailable");
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
        Assert.NotNull(backend);
        try
        {
            Assert.True(PspCutAnimationCatalog.TryRead(backend, out var map));
            Assert.NotNull(map);
            var owner = Assert.Single(map.SkinRigs.Bindings, binding => binding.SkinNameChecksum == skinKey);
            var entry = Assert.Single(backend.Entries, candidate => candidate.Offset == owner.SkinOffset
                                                                    && candidate.Crc == skinKey &&
                                                                    candidate.Size == owner.SkinSize);
            var source = new ArchiveAssetSource(backend, entry);
            Assert.True(PspCutSkinRigResolver.TryPrepare(backend, entry,
                PspGeMeshFile.Parse(source.ReadBytes()), map.SkinRigs, out var prepared));
            Assert.NotNull(prepared);
            return new Fixture(backend, source, map, prepared.Skeleton, owner.SkeletonEntryName);
        }
        catch
        {
            backend.FileSystem.Dispose();
            throw;
        }
    }

    private static MeshImportRequest Request(
        Fixture fixture, bool all = false, IReadOnlyList<int>? indices = null,
        bool omitPreparedRig = false, Ps2Skeleton? preparedRig = null, string? rigName = null,
        string? skeletonPath = null, float scale = 1, AssetSource? source = null,
        IReadOnlyList<(string Name, SkaAnimation Animation)>? externalAnimations = null)
    {
        return new MeshImportRequest
        {
            Source = source ?? fixture.Source,
            FileName = fixture.Source.EntryName,
            OutputStem = "fixture",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeAllPspCutAnimations = all,
            PspCutAnimationIndices = indices,
            PreparedSkeleton = omitPreparedRig ? null : preparedRig ?? fixture.Rig,
            PreparedSkeletonSourceName = omitPreparedRig ? null : rigName ?? fixture.RigName,
            SkeletonPath = skeletonPath,
            SkaAnimations = externalAnimations,
            WorldzoneScale = scale,
            CancellationToken = TestContext.Current.CancellationToken
        };
    }

    private static void AssertCompleteLocalChannels(ModelAnimation animation, int bones, float duration)
    {
        Assert.Equal(bones * 3, animation.Channels.Count);
        for (var bone = 0; bone < bones; bone++)
        {
            _ = Channel(animation, bone, ModelAnimationProperty.Rotation);
            _ = Channel(animation, bone, ModelAnimationProperty.Translation);
            var scale = Channel(animation, bone, ModelAnimationProperty.Scale);
            Assert.All(scale.Values, value => Assert.Equal(1, value));
        }

        foreach (var channel in animation.Channels)
        {
            Assert.Equal(0, channel.SkeletonIndex);
            Assert.Equal(ModelAnimationInterpolation.Linear, channel.Interpolation);
            Assert.NotEmpty(channel.Times);
            Assert.Equal(0f, channel.Times[0]);
            Assert.Equal(duration, channel.Times[^1]);
            Assert.All(channel.Times, time => Assert.InRange(time, 0, duration));
            Assert.Equal(channel.KeyCount * channel.ValueStride, channel.Values.Length);
            Assert.All(channel.Values, value => Assert.True(float.IsFinite(value)));
            for (var index = 1; index < channel.Times.Length; index++)
            {
                Assert.True(channel.Times[index] > channel.Times[index - 1]);
            }

            if (channel.Property == ModelAnimationProperty.Rotation)
            {
                for (var index = 0; index < channel.Values.Length; index += 4)
                {
                    Assert.InRange(new Quaternion(channel.Values[index], channel.Values[index + 1],
                        channel.Values[index + 2], channel.Values[index + 3]).Length(), 0.99999f, 1.00001f);
                }
            }
        }
    }

    private static ModelAnimationChannel Channel(ModelAnimation animation, int bone, ModelAnimationProperty property)
    {
        return Assert.Single(animation.Channels, channel => channel.BoneIndex == bone && channel.Property == property);
    }

    private static PoseSources ReadPoseSources(Fixture fixture, int segment, uint parentBodyKey = 0)
    {
        SkaAnimation ReadAnimation(uint objectKey)
        {
            var entry = Assert.Single(fixture.Backend.Entries, candidate =>
                candidate.Crc == unchecked(objectKey + 10u * (uint)segment)
                && candidate.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase));
            var source = new ArchiveAssetSource(fixture.Backend, entry);
            var tables = SkaArchiveCompressionTableResolver.TryResolve(source);
            Assert.NotNull(tables);
            return SkaFile.Parse(source.ReadBytes(), tables);
        }

        var animation = ReadAnimation(fixture.Source.Entry.Crc);
        var oba = Assert.Single(fixture.Backend.Entries, entry => entry.Crc == (uint)segment
                                                                  && entry.Name.EndsWith(".oba",
                                                                      StringComparison.OrdinalIgnoreCase));
        var objects = SkaFile.ParseLegacyExact(fixture.Backend.ReadEntryBytes(oba));
        var world = Assert.Single(objects.BoneTracks, track =>
            track.BoneNameChecksum == (parentBodyKey == 0 ? fixture.Source.Entry.Crc : parentBodyKey));
        if (parentBodyKey == 0)
        {
            return new PoseSources(animation, world, null, null);
        }

        var parentOwner = Assert.Single(fixture.Map.SkinRigs.Bindings,
            binding => binding.SkinNameChecksum == parentBodyKey);
        var parentEntry = Assert.Single(fixture.Backend.Entries, entry =>
            entry.Crc == parentOwner.SkeletonNameChecksum && entry.Offset == parentOwner.SkeletonOffset
                                                          && entry.Size == parentOwner.SkeletonSize &&
                                                          entry.Name == parentOwner.SkeletonEntryName);
        return new PoseSources(animation, world,
            RuntimeRig(Ps2SkeletonFile.Parse(fixture.Backend.ReadEntryBytes(parentEntry))),
            ReadAnimation(parentBodyKey));
    }

    private static Matrix4x4[] SourceGlobalMatrices(PoseSources source, Ps2Skeleton rig, float time)
    {
        var actor = SourceLocalMatrix(source.World, time);
        if (source is { ParentRig: { } parent, ParentAnimation: { } parentAnimation })
        {
            var parentPose = GlobalMatrices(parent,
                bone => SourceLocalMatrix(parentAnimation.BoneTracks[bone], time));
            var neck = Array.FindIndex(parent.Bones, bone => bone.NameChecksum == 0x5A0E0860);
            Assert.True(neck >= 0);
            var inverse = parent.Bones[neck].InverseBindMatrix;
            var attachment = RuntimeUniformInverse(inverse) * (inverse * parentPose[neck]);
            var dummy = Array.FindIndex(parent.Bones, bone => bone.NameChecksum == 0x9F173EEB);
            if (dummy >= 0)
            {
                // Runtime GetBoneMatrix adjusts the orientation through the
                // dummy-scale neutral inverse. GetBonePosition retains the
                // original animated neck origin; it does not transform that
                // point through the dummy inverse or a separate head OBA.
                var position = attachment.Translation;
                attachment.Translation = Vector3.Zero;
                var basis = parent.Bones[dummy].InverseBindMatrix * attachment;
                basis.Translation = position;
                attachment = basis;
            }

            actor = attachment * actor;
        }

        var result = GlobalMatrices(rig, bone => SourceLocalMatrix(source.Animation.BoneTracks[bone], time));
        for (var bone = 0; bone < result.Length; bone++)
        {
            result[bone] *= actor;
        }

        return result;
    }

    // Independent source-side construction: use explicit row dot products for
    // the PSP transpose/negative-translation inverse, not Matrix4x4.Invert or
    // the production CUT skeleton helper. Preserve the original pose fields.
    private static Matrix4x4 RuntimeUniformInverse(Matrix4x4 value)
    {
        var t = value.Translation;
        return new Matrix4x4(
            value.M11, value.M21, value.M31, 0,
            value.M12, value.M22, value.M32, 0,
            value.M13, value.M23, value.M33, 0,
            -Vector3.Dot(t, new Vector3(value.M11, value.M12, value.M13)),
            -Vector3.Dot(t, new Vector3(value.M21, value.M22, value.M23)),
            -Vector3.Dot(t, new Vector3(value.M31, value.M32, value.M33)), 1);
    }

    private static Ps2Skeleton RuntimeRig(Ps2Skeleton source)
    {
        var bones = new Ps2Bone[source.Bones.Length];
        for (var index = 0; index < bones.Length; index++)
        {
            var bone = source.Bones[index];
            var neutral = Matrix4x4.CreateFromQuaternion(bone.LocalRotation)
                          * Matrix4x4.CreateTranslation(bone.LocalTranslation);
            if (bone.ParentIndex >= 0)
            {
                neutral *= RuntimeUniformInverse(bones[bone.ParentIndex].InverseBindMatrix);
            }

            bones[index] = new Ps2Bone
            {
                NameChecksum = bone.NameChecksum,
                ParentChecksum = bone.ParentChecksum,
                FlipChecksum = bone.FlipChecksum,
                ParentIndex = bone.ParentIndex,
                LocalRotation = bone.LocalRotation,
                LocalTranslation = bone.LocalTranslation,
                InverseBindMatrix = RuntimeUniformInverse(neutral)
            };
        }

        return new Ps2Skeleton { Version = source.Version, Flags = source.Flags, Bones = bones };
    }

    private static Matrix4x4[] GlobalMatrices(Ps2Skeleton rig, Func<int, Matrix4x4> local)
    {
        var result = new Matrix4x4[rig.Bones.Length];
        for (var bone = 0; bone < result.Length; bone++)
        {
            var parent = rig.Bones[bone].ParentIndex;
            Assert.True(parent < bone);
            result[bone] = parent < 0 ? local(bone) : local(bone) * result[parent];
        }

        return result;
    }

    private static Matrix4x4 SourceLocalMatrix(SkaBoneTrack track, float time)
    {
        return Matrix4x4.CreateFromQuaternion(SourceRotation(track.RotationKeys, time))
               * Matrix4x4.CreateTranslation(SourceTranslation(track.TranslationKeys, time));
    }

    private static Quaternion SourceRotation(SkaRotationKey[] keys, float time)
    {
        if (keys.Length == 0)
        {
            return Quaternion.Identity;
        }

        if (time <= keys[0].Time)
        {
            return Quaternion.Normalize(keys[0].Rotation);
        }

        for (var index = 1; index < keys.Length; index++)
        {
            if (time > keys[index].Time)
            {
                continue;
            }

            var left = keys[index - 1];
            var right = keys[index];
            var fraction = (time - left.Time) / (right.Time - left.Time);
            var q = right.Rotation;
            if (Quaternion.Dot(left.Rotation, q) < 0)
            {
                q = Quaternion.Negate(q);
            }
            // Do not normalize the quantized endpoints before interpolating.
            // The runtime blends their original components then normalizes.
            return Quaternion.Normalize(left.Rotation * (1 - fraction) + q * fraction);
        }

        return Quaternion.Normalize(keys[^1].Rotation);
    }

    private static Vector3 SourceTranslation(SkaTranslationKey[] keys, float time)
    {
        Assert.NotEmpty(keys);
        if (time <= keys[0].Time)
        {
            return keys[0].Translation;
        }

        for (var index = 1; index < keys.Length; index++)
        {
            if (time > keys[index].Time)
            {
                continue;
            }

            var left = keys[index - 1];
            var right = keys[index];
            return Vector3.Lerp(left.Translation, right.Translation,
                (time - left.Time) / (right.Time - left.Time));
        }

        return keys[^1].Translation;
    }

    private static Matrix4x4 PortableLocalMatrix(ModelAnimation animation, int bone, float time)
    {
        return Matrix4x4.CreateFromQuaternion(PortableRotation(Channel(animation, bone,
                   ModelAnimationProperty.Rotation), time))
               * Matrix4x4.CreateTranslation(PortableTranslation(Channel(animation, bone,
                   ModelAnimationProperty.Translation), time));
    }

    private static (int Left, int Right, float Fraction) PortableSpan(ModelAnimationChannel channel, float time)
    {
        if (time <= channel.Times[0])
        {
            return (0, 0, 0);
        }

        var index = Array.BinarySearch(channel.Times, time);
        if (index >= 0)
        {
            return (index, index, 0);
        }

        index = ~index;
        if (index == channel.Times.Length)
        {
            return (index - 1, index - 1, 0);
        }

        return (index - 1, index,
            (time - channel.Times[index - 1]) / (channel.Times[index] - channel.Times[index - 1]));
    }

    private static Quaternion PortableRotation(ModelAnimationChannel channel, float time)
    {
        Quaternion Value(int index)
        {
            return new Quaternion(channel.Values[index * 4], channel.Values[index * 4 + 1],
                channel.Values[index * 4 + 2], channel.Values[index * 4 + 3]);
        }

        var (left, right, fraction) = PortableSpan(channel, time);
        return Quaternion.Normalize(Quaternion.Slerp(Value(left), Value(right), fraction));
    }

    private static Vector3 PortableTranslation(ModelAnimationChannel channel, float time)
    {
        Vector3 Value(int index)
        {
            return new Vector3(channel.Values[index * 3], channel.Values[index * 3 + 1],
                channel.Values[index * 3 + 2]);
        }

        var (left, right, fraction) = PortableSpan(channel, time);
        return Vector3.Lerp(Value(left), Value(right), fraction);
    }

    private static Vector3 SkinPoint(Vector3 point, ModelBoneInfluences influence,
        Ps2Skeleton rig, Matrix4x4[] pose)
    {
        Vector3 Contribution(int bone, float weight)
        {
            return weight.Equals(0f)
                ? Vector3.Zero
                : Vector3.Transform(point, rig.Bones[bone].InverseBindMatrix * pose[bone]) * weight;
        }

        return Contribution(influence.Joint0, influence.Weight0) + Contribution(influence.Joint1, influence.Weight1)
                                                                 + Contribution(influence.Joint2, influence.Weight2) +
                                                                 Contribution(influence.Joint3, influence.Weight3);
    }

    private static void AssertRigidPoseNear(Matrix4x4 expected, Matrix4x4 actual,
        float rotationTolerance, float translationTolerance)
    {
        Assert.True(Matrix4x4.Decompose(expected, out _, out var expectedQ, out var expectedT));
        Assert.True(Matrix4x4.Decompose(actual, out _, out var actualQ, out var actualT));
        AssertQuaternionNear(expectedQ, actualQ, rotationTolerance);
        AssertVectorNear(expectedT, actualT, translationTolerance);
    }

    private static void AssertQuaternionNear(Quaternion expected, Quaternion actual, float tolerance)
    {
        expected = Quaternion.Normalize(expected);
        actual = Quaternion.Normalize(actual);
        if (Quaternion.Dot(expected, actual) < 0)
        {
            actual = Quaternion.Negate(actual);
        }

        Assert.InRange((expected - actual).Length(), 0, tolerance);
    }

    private static void AssertVectorNear(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, tolerance);
    }

    private static void AssertGeometryAndRigEqual(ModelDocument expected, ModelDocument actual)
    {
        var before = expected.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        var after = actual.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.NotEmpty(before);
        Assert.True(before.Sum(primitive => primitive.TriangleCount) > 0);
        Assert.Equal(before.Length, after.Length);
        for (var index = 0; index < before.Length; index++)
        {
            Assert.Equal(before[index].Name, after[index].Name);
            Assert.Equal(before[index].MaterialIndex, after[index].MaterialIndex);
            Assert.Equal(before[index].Topology, after[index].Topology);
            Assert.Equal(before[index].Vertices, after[index].Vertices);
            Assert.Equal(before[index].Indices, after[index].Indices);
            Assert.Equal(before[index].Skin?.SkeletonIndex, after[index].Skin?.SkeletonIndex);
            Assert.Equal(before[index].Skin?.Influences, after[index].Skin?.Influences);
        }

        Assert.Equal(expected.Skeletons.Count, actual.Skeletons.Count);
        for (var index = 0; index < expected.Skeletons.Count; index++)
        {
            Assert.Equal(expected.Skeletons[index].RootTransform, actual.Skeletons[index].RootTransform);
            var left = expected.Skeletons[index].Bones;
            var right = actual.Skeletons[index].Bones;
            Assert.Equal(left.Count, right.Count);
            for (var bone = 0; bone < left.Count; bone++)
            {
                Assert.Equal(left[bone].NativeChecksum, right[bone].NativeChecksum);
                Assert.Equal(left[bone].ParentIndex, right[bone].ParentIndex);
                Assert.Equal(left[bone].LocalTransform, right[bone].LocalTransform);
                Assert.Equal(left[bone].InverseBindMatrix, right[bone].InverseBindMatrix);
            }
        }
    }

    private sealed record Fixture(
        ArchiveAssetBackend Backend,
        ArchiveAssetSource Source,
        PspCutAnimationCatalog.Map Map,
        Ps2Skeleton Rig,
        string RigName) : IDisposable
    {
        public void Dispose()
        {
            Backend.FileSystem.Dispose();
        }
    }

    private sealed record PoseSources(
        SkaAnimation Animation,
        SkaBoneTrack World,
        Ps2Skeleton? ParentRig,
        SkaAnimation? ParentAnimation);
}
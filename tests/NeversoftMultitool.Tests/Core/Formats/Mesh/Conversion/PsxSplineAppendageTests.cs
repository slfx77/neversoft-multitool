// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that Doctor Octopus's tentacles and Scorpion's tail are built as Spider-Man PS1 (final) builds them every
///     frame: the game's samples, ribbon facing, claw aim and tail rings.
/// </summary>
public sealed class PsxSplineAppendageTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    private static readonly int[] RingRadii = [15, 15, 14, 14, 13, 13, 13, 12, 12, 11, 11, 11, 10, 10, 10, 9, 9, 9, 9, 9, 9];

    /// <summary>Each ribbon point's axis runs from the next point to it; the claw looks along the last chord, level.</summary>
    [Fact]
    public void TentacleFramesFollowTheGamesRibbonAndClawRules()
    {
        var chains = Enumerable.Range(0, 4)
            .Select(chain => new PsxSplineControllerChain(Enumerable.Range(chain * 7, 7).ToArray(), new Vector3[7]))
            .ToArray();
        var file = SyntheticFile(28);
        var rig = PsxSplineAppendageRig.TryCreate(file, chains);
        Assert.NotNull(rig);
        Assert.Equal(4 * 19 + 4, rig.BoneCount);
        var worlds = Enumerable.Range(0, 28).Select(static index => Matrix4x4.CreateTranslation(
            new Vector3(index * 3.5f, MathF.Sin(index * 0.7f) * 9f, MathF.Cos(index * 0.4f) * 6f))).ToArray();

        var frames = PsxSplineAppendageFrames.Evaluate(rig, worlds);

        for (var tentacle = 0; tentacle < 4; tentacle++)
        {
            var points = PsxSplineAppendageFrames.Samples(PsxSplineBezier.OckSamples, chains[tentacle], worlds);
            for (var point = 0; point < 19; point++)
            {
                var frame = frames[rig.RibbonBone(tentacle, point) - rig.FirstBone];
                var segment = Math.Min(point, 17);
                Assert.Equal(points[point], frame.Position);
                AssertClose(Vector3.Normalize(points[segment] - points[segment + 1]), frame.Turn(Vector3.UnitY));
                Assert.InRange(MathF.Abs(Vector3.Dot(frame.Turn(Vector3.UnitY), frame.Turn(Vector3.UnitZ))), 0f, 1e-5f);
            }

            var claw = frames[rig.ClawBone(tentacle) - rig.FirstBone];
            Assert.Equal(points[18], claw.Position);
            // The claw's local -Z in the game's axes is its document-local +Z; its local X stays level.
            AssertClose(Vector3.Normalize(points[18] - points[17]), claw.Turn(Vector3.UnitZ));
            Assert.InRange(MathF.Abs(claw.Turn(Vector3.UnitX).Y), 0f, 1e-5f);
        }
    }

    /// <summary>Each tail ring takes T forward, X = normalize(T x U of the ring before) and U = X x T, seeded on the body.</summary>
    [Fact]
    public void TailFramesFollowTheGamesRingRule()
    {
        var chain = new PsxSplineControllerChain(Enumerable.Range(17, 7).ToArray(), new Vector3[7], 16);
        var file = SyntheticFile(24);
        var rig = PsxSplineAppendageRig.TryCreate(file, [chain]);
        Assert.NotNull(rig);
        Assert.True(rig.IsTail);
        Assert.Equal(21, rig.BoneCount);
        var worlds = Enumerable.Range(0, 24).Select(static index => index < 17
            ? Matrix4x4.Identity
            : Matrix4x4.CreateTranslation(new Vector3(MathF.Sin(index) * 20f, -index * 15f, (index - 17) * 30f))).ToArray();

        var frames = PsxSplineAppendageFrames.Evaluate(rig, worlds);

        var samples = PsxSplineAppendageFrames.Samples(PsxSplineBezier.ScorpionSamples, chain, worlds);
        var up = Vector3.Normalize(rig.BodyPoint(1) - rig.BodyPoint(0));
        for (var ring = 1; ring <= 21; ring++)
        {
            var frame = frames[rig.RingBone(ring) - rig.FirstBone];
            var forward = Vector3.Normalize(samples[ring + 1] - samples[ring]);
            var side = Vector3.Normalize(Vector3.Cross(forward, up));
            up = Vector3.Cross(side, forward);
            Assert.Equal(samples[ring], frame.Position);
            AssertClose(forward, frame.Turn(Vector3.UnitZ));
            AssertClose(side, frame.Turn(Vector3.UnitY));
            AssertClose(up, frame.Turn(Vector3.UnitX));
        }
    }

    /// <summary>
    ///     Doctor Octopus gets 19 ribbon joints and a claw joint per tentacle, four ribbons of 18 quads and four claws;
    ///     every added joint rests exactly and is keyed through the clip.
    /// </summary>
    /// <param name="stem">The figure file's name without its extension.</param>
    [Theory]
    [InlineData("docock")]
    [InlineData("superock")]
    public void OckGetsRibbonJointsRibbonsAndClaws(string stem)
    {
        var document = ParseWithOwnClip(stem, out var source, out var file);
        var rig = Rig(file, source);
        var skeleton = Assert.Single(document.Skeletons);

        Assert.False(rig.IsTail);
        Assert.Equal(file.Objects.Count + 80, skeleton.Bones.Count);
        Assert.True(rig.IsBuiltOn(skeleton));
        Assert.All(skeleton.Bones.Skip(rig.FirstBone), static bone =>
            Assert.True(PsxV6SceneAdapter.TryExactComponents(bone.LocalTransform, out _)));
        var ribbons = document.Meshes[0].Primitives
            .Where(static primitive => primitive.NativeMetadata is [PsxSplineRibbonMetadata]).ToArray();
        Assert.Equal(4, ribbons.Length);
        Assert.All(ribbons, ribbon =>
        {
            Assert.Equal(36, ribbon.TriangleCount);
            var metadata = Assert.IsType<PsxSplineRibbonMetadata>(Assert.Single(ribbon.NativeMetadata));
            Assert.Equal(19, metadata.Joints.Count);
            Assert.Equal(10f / file.TranslationDivisor, metadata.HalfWidth, 1e-5f);
            Assert.All(ribbon.Vertices, static vertex =>
                Assert.True(vertex.TexCoord is { X: > 0f and < 1f, Y: > 0f and < 1f }));
        });
        var claws = document.Meshes[0].Primitives.Where(static primitive => primitive.Name.EndsWith("_claw",
            StringComparison.Ordinal)).ToArray();
        Assert.Equal(4 * 40, claws.Sum(static claw => claw.TriangleCount));
        Assert.Equal(Enumerable.Range(0, 4).Select(rig.ClawBone).ToHashSet(),
            claws.SelectMany(static claw => claw.Skin!.Influences).Select(static influence => influence.Joint0)
                .ToHashSet());
        var clip = Assert.Single(document.Animations);
        for (var bone = rig.FirstBone; bone < skeleton.Bones.Count; bone++)
        {
            Assert.Contains(clip.Channels, channel => channel.BoneIndex == bone &&
                                                      channel.Property == ModelAnimationProperty.Rotation &&
                                                      channel.Interpolation == ModelAnimationInterpolation.Step);
        }
    }

    /// <summary>
    ///     Turned to an arbitrary camera, the vertices of ribbon point i sit at P(i) less and plus 10 world units along
    ///     normalize(d x (Cam - P(i + 1))), d = P(i) - P(i + 1), as the ribbon draw places them, at rest and at a key.
    /// </summary>
    [Fact]
    public void OckRibbonVerticesFaceTheCameraAsTheGameDrawsThem()
    {
        var animated = ParseWithOwnClip("docock", out var source, out var file);
        var rig = Rig(file, source);
        var skeleton = animated.Skeletons[0];
        var clip = Assert.Single(animated.Animations);
        var sampler = new PsxSkeletonPoseSampler(skeleton, rig.FirstBone);
        var channels = PsxSkeletonPoseSampler.Channels(clip, 0, rig.FirstBone);
        var key = clip.Channels.First(channel => channel.BoneIndex == rig.FirstBone).Times;
        var time = key[key.Length / 2];
        AssertRibbonsFaceTheCamera(animated, rig, file, sampler.Sample(channels, time),
            bone => KeyedWorld(clip, bone, time));

        var rest = ParseRest("docock");
        AssertRibbonsFaceTheCamera(rest, rig, file, new PsxSkeletonPoseSampler(rest.Skeletons[0], rig.FirstBone).Rest(),
            bone => rest.Skeletons[0].Bones[bone].LocalTransform);
    }

    /// <summary>Scorpion's tail has 21 ring joints and 88 quads; its first ring rides his body and its last his hook.</summary>
    [Fact]
    public void ScorpionTailHasTheGamesRingsAndEnds()
    {
        var document = ParseWithOwnClip("scorpion", out var source, out var file);
        var rig = Rig(file, source);
        var skeleton = document.Skeletons[0];

        Assert.True(rig.IsTail);
        Assert.Equal(file.Objects.Count + 21, skeleton.Bones.Count);
        var tail = Assert.Single(document.Meshes[0].Primitives,
            static primitive => primitive.NativeMetadata is [PsxScorpionTailMetadata]);
        Assert.Equal(176, tail.TriangleCount);
        Assert.Equal(352, tail.Vertices.Length);
        var influences = tail.Skin!.Influences;
        for (var side = 0; side < 4; side++)
        {
            // Face (r, s) is quad 4r + s; its slot 0 is corner (r, s) and its slot 1 corner (r + 1, s).
            Assert.Equal(1, influences[4 * side].Joint0);
            Assert.Equal(16, influences[4 * (4 * 21 + side) + 1].Joint0);
            for (var ring = 1; ring <= 21; ring++)
            {
                var corner = 4 * (4 * ring + side);
                var bone = rig.RingBone(ring);
                Assert.Equal(bone, influences[corner].Joint0);
                var centre = skeleton.Bones[bone].LocalTransform.Translation;
                Assert.Equal(RingRadii[ring - 1] / file.TranslationDivisor,
                    Vector3.Distance(centre, tail.Vertices[corner].Position), 1e-3f);
            }
        }
    }

    /// <summary>The Lizard has no appendage code (lizard.bin is 956 bytes), so it gets no added joint or surface.</summary>
    [Fact]
    public void LizardGetsNoAppendage()
    {
        var found = paths.FindSampleFile(SpiderMan, "lizard.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} lizard.psx is unavailable.");
        var source = new FileSystemAssetSource(found!);
        var file = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(file);

        var document = Parse(source, "lizard", null, null);

        Assert.Null(PsxSplineAppendageRig.TryCreate(file,
            PsxSplineAppendageGeometry.DiscoverControllerChains(file, source, source.ReadBytes())));
        Assert.Equal(file.Objects.Count, Assert.Single(document.Skeletons).Bones.Count);
        Assert.DoesNotContain(document.Meshes.SelectMany(static mesh => mesh.Primitives), static primitive =>
            primitive.NativeMetadata.Any(static metadata => metadata is PsxSplineRibbonMetadata or PsxScorpionTailMetadata));
    }

    /// <summary>The GLB declares each ribbon joint's turn; the Blender package writes it in the joint's own frame.</summary>
    [Fact]
    public void WritersDeclareTheRibbonJointsFacing()
    {
        var document = ParseWithOwnClip("docock", out _, out _);
        var joints = document.Meshes[0].Primitives.SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxSplineRibbonMetadata>().SelectMany(static ribbon => ribbon.Joints).ToArray();
        Assert.Equal(76, joints.Length);

        var (glbBytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glbBytes);
        using (var stream = new MemoryStream(glbBytes, false))
        {
            var model = ModelRoot.ReadGLB(stream);
            Assert.Equal(76, model.LogicalNodes.Count(static node =>
                node.Extras is JsonObject extras && extras[GltfSplineRibbonJointExtras.Key] is JsonObject));
        }

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "docock.blend", TestContext.Current.CancellationToken);
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var bones = manifest.RootElement.GetProperty("Skeletons")[0].GetProperty("Bones");
        foreach (var joint in joints)
        {
            var bone = bones[joint.BoneIndex];
            Assert.True(bone.TryGetProperty("NodeLockedBillboard", out var declaration));
            Assert.Equal("CameraPosition", declaration.GetProperty("Aim").GetString());
            // Row-vector rest: its second row is the bone's +Y, its third its +Z.
            var rest = bone.GetProperty("LocalTransform").EnumerateArray().Select(static value => value.GetSingle())
                .ToArray();
            AssertClose(joint.Axis, new Vector3(rest[4], rest[5], rest[6]));
            AssertClose(joint.Front, new Vector3(rest[8], rest[9], rest[10]));
        }
    }

    private static void AssertRibbonsFaceTheCamera(NmtModelDocument document, PsxSplineAppendageRig rig,
        PsxMeshFile file, IReadOnlyList<Matrix4x4> worlds, Func<int, Matrix4x4> jointWorld)
    {
        var skeleton = document.Skeletons[0];
        var halfWidth = 10f / file.TranslationDivisor;
        foreach (var ribbon in document.Meshes[0].Primitives.Where(static primitive =>
                     primitive.NativeMetadata is [PsxSplineRibbonMetadata]))
        {
            var metadata = (PsxSplineRibbonMetadata)ribbon.NativeMetadata[0];
            var tentacle = Enumerable.Range(0, 4).Single(index =>
                rig.RibbonBone(index, 0) == metadata.Joints[0].BoneIndex);
            var points = PsxSplineAppendageFrames.Samples(PsxSplineBezier.OckSamples, rig.Chains[tentacle], worlds);
            var eye = points[9] + new Vector3(37f, 23f, 51f);
            var camera = new CameraPose(eye, points[9] - eye, Vector3.UnitY);
            for (var point = 0; point < 19; point++)
            {
                var joint = metadata.Joints[point];
                var preFacing = jointWorld(joint.BoneIndex);
                AssertClose(points[point], preFacing.Translation);
                var faced = SceneBillboardEvaluator.Evaluate(PsxSplineRibbonScene.Declaration(joint), preFacing,
                    camera);
                var skin = skeleton.Bones[joint.BoneIndex].InverseBindMatrix * faced;
                var next = point < 18 ? point + 1 : 18;
                var d = point < 18 ? points[point] - points[point + 1] : points[17] - points[18];
                var side = Vector3.Normalize(Vector3.Cross(d, eye - points[next]));
                // Point i < 18 is slots 0 and 2 of quad i; point 18 is slots 1 and 3 of quad 17.
                var quad = 4 * Math.Min(point, 17);
                var (minus, plus) = point < 18 ? (quad, quad + 2) : (quad + 1, quad + 3);
                AssertClose(points[point] - side * halfWidth, Vector3.Transform(ribbon.Vertices[minus].Position, skin),
                    2e-3f);
                AssertClose(points[point] + side * halfWidth, Vector3.Transform(ribbon.Vertices[plus].Position, skin),
                    2e-3f);
            }
        }
    }

    private static Matrix4x4 KeyedWorld(ModelAnimation clip, int bone, float time)
    {
        var translation = clip.Channels.Single(channel =>
            channel.BoneIndex == bone && channel.Property == ModelAnimationProperty.Translation);
        var rotation = clip.Channels.Single(channel =>
            channel.BoneIndex == bone && channel.Property == ModelAnimationProperty.Rotation);
        var key = Array.IndexOf(translation.Times, time);
        Assert.True(key >= 0);
        var q = new Quaternion(rotation.Values[key * 4], rotation.Values[key * 4 + 1], rotation.Values[key * 4 + 2],
            rotation.Values[key * 4 + 3]);
        var t = new Vector3(translation.Values[key * 3], translation.Values[key * 3 + 1],
            translation.Values[key * 3 + 2]);
        return Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
    }

    private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance = 1e-4f)
    {
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}.");
    }

    private static PsxMeshFile SyntheticFile(int objectCount)
    {
        return new PsxMeshFile
        {
            Version = 0x04,
            Objects = Enumerable.Range(0, objectCount).Select(static index => new PsxMeshObject
            {
                MeshIndex = (ushort)index,
                ParentIndex = -1
            }).ToList(),
            Meshes = [],
            MeshNameHashes = new uint[objectCount],
            TextureHashes = [],
            HasHierarchy = true,
            IsSuperModel = true,
            ScaleDivisor = 36f,
            TranslationDivisor = 2.25f
        };
    }

    private static PsxSplineAppendageRig Rig(PsxMeshFile file, AssetSource source)
    {
        var rig = PsxSplineAppendageRig.TryCreate(file,
            PsxSplineAppendageGeometry.DiscoverControllerChains(file, source, source.ReadBytes()));
        Assert.NotNull(rig);
        return rig;
    }

    private NmtModelDocument ParseRest(string stem)
    {
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
        return Parse(new FileSystemAssetSource(found!), stem, null, null);
    }

    private NmtModelDocument ParseWithOwnClip(string stem, out AssetSource source, out PsxMeshFile file)
    {
        var token = TestContext.Current.CancellationToken;
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
        var fileSource = new FileSystemAssetSource(found!);
        source = fileSource;
        var parsed = PsxMeshFile.Parse(fileSource.ReadBytes());
        Assert.NotNull(parsed);
        file = parsed;
        var probe = AnimationDiscovery.FindForCharacter(fileSource, parsed.Objects.Count, token).First(candidate =>
            candidate is { FrameCount: > 1, Source: PsxAnimationSource own } &&
            ReferenceEquals(own.BankSource, fileSource));
        var animation = ((PsxAnimationSource)probe.Source).Decode();
        return Parse(fileSource, stem, new PsxAnimationOptions(), [new PsxAnimationClip(probe.DisplayName, animation)]);
    }

    private static NmtModelDocument Parse(AssetSource source, string stem, PsxAnimationOptions? options,
        IReadOnlyList<PsxAnimationClip>? clips)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = options,
            PsxAnimationClips = clips,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }
}

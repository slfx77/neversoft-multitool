using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspCutAnimationPlacementTests(TestPaths paths, ITestOutputHelper output)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Fact]
    public void Body_ComposesNoncommutingActorMotionAndRetainsAuthoredGlobalKnots()
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 2.5f);
        var source = Animation(Track(0, [new SkaRotationKey(10, Quaternion.Identity), new SkaRotationKey(12, q)],
        [
            new SkaTranslationKey(10, new Vector3(2, 3, 4)), new SkaTranslationKey(11, new Vector3(4, 6, 8)),
            new SkaTranslationKey(12, Vector3.One)
        ]));
        var world = Track(5, [
                new SkaRotationKey(10, Quaternion.Identity), new SkaRotationKey(12,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2))
            ],
            [
                new SkaTranslationKey(10, new Vector3(100, 200, 300)),
                new SkaTranslationKey(12, new Vector3(120, 260, 310))
            ]);
        var rig = Rig((1u, -1, Matrix4x4.Identity));
        var result =
            PspCutAnimationPlacement.Compose(source, rig, world, new PspCutAnimationCatalog.Segment(3, 10, 12), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Duration);
        Assert.Contains(result.BoneTracks[0].RotationKeys, key => key.Time.Equals(1f));
        Assert.Equal(Matrix4x4.Identity, rig.Bones[0].InverseBindMatrix);
        for (var step = 0; step <= 200; step++)
        {
            var time = step / 100f;
            var expected = SampleSource(source.BoneTracks[0], 10 + time) * SampleSource(world, 10 + time);
            AssertPose(expected, SamplePortable(result.BoneTracks[0], time));
        }
    }

    [Fact]
    public void PortableRotation_ApproximatesRawNonunitNlerpAtQuarterPointsNotOnlyMidpoints()
    {
        var end = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 2.9f) * 1.005f;
        var source = Animation(Track(0), Track(1,
            [new SkaRotationKey(10, Quaternion.Identity), new SkaRotationKey(12, end)]));
        var rig = Rig((1u, -1, Matrix4x4.Identity), (2u, 0, Matrix4x4.Identity));
        var result =
            PspCutAnimationPlacement.Compose(source, rig, Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.BoneTracks[1].RotationKeys.Length > 2);
        for (var step = 0; step <= 1000; step++)
        {
            var time = step / 500f;
            AssertPose(SampleSource(source.BoneTracks[1], 10 + time), SamplePortable(result.BoneTracks[1], time));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Head_UsesAnimatedParentNeckAndOptionalDummyOrientationWithoutChangingPosition(bool dummy)
    {
        var head = Animation(Track(0, [new SkaRotationKey(10, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f))],
            [new SkaTranslationKey(10, new Vector3(1, 2, 3))]));
        var headRig = Rig((7u, -1, Matrix4x4.Identity));
        var dummyInverse = Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(40, 50, 60);
        var parentRig = Rig((dummy ? PspCutAnimationPlacement.DummyScaleName : 1u, -1, dummyInverse),
            (PspCutAnimationPlacement.NeckName, 0, Matrix4x4.Identity));
        var parent = Animation(
            Track(0, [new SkaRotationKey(10, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f))],
                [new SkaTranslationKey(10, new Vector3(3, 4, 5))]),
            Track(1,
                [
                    new SkaRotationKey(10, Quaternion.Identity),
                    new SkaRotationKey(12, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.3f))
                ],
                [new SkaTranslationKey(10, new Vector3(0, 20, 2))]));
        var world = Track(9, [new SkaRotationKey(10, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f))],
            [new SkaTranslationKey(10, new Vector3(100, 200, 300))]);
        var result = PspCutAnimationPlacement.Compose(head, headRig, world, new PspCutAnimationCatalog.Segment(0, 10, 12), parentRig, parent, cancellationToken: TestContext.Current.CancellationToken);
        for (var step = 0; step <= 100; step++)
        {
            var time = step / 50f;
            var neck = SampleSource(parent.BoneTracks[1], 10 + time) * SampleSource(parent.BoneTracks[0], 10 + time);
            var position = Vector3.Transform(neck.Translation, SampleSource(world, 10 + time));
            if (dummy)
            {
                neck.Translation = Vector3.Zero;
                neck = dummyInverse * neck;
            }

            var attachment = neck * SampleSource(world, 10 + time);
            attachment.Translation = position;
            AssertPose(SampleSource(head.BoneTracks[0], 10 + time) * attachment,
                SamplePortable(result.BoneTracks[0], time));
        }
    }

    [Fact]
    public void EmptyRootQ_UsesLiteralIdentityThenAuthoredWorldBasisNotNeutralRootRotation()
    {
        var source = Animation(Track(0, []));
        var rig = Rig((1u, -1, Matrix4x4.CreateRotationZ(1)));
        var worldQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var result = PspCutAnimationPlacement.Compose(source, rig, Track(0, [new SkaRotationKey(10, worldQ)]), new PspCutAnimationCatalog.Segment(0, 10, 12), cancellationToken: TestContext.Current.CancellationToken);
        var keys = result.BoneTracks[0].RotationKeys;
        Assert.Equal(2, keys.Length);
        Assert.InRange(Vector3.Distance(Vector3.UnitY, Vector3.Transform(Vector3.UnitZ, keys[0].Rotation)), 0, 1e-6f);
    }

    [Fact]
    public void Head_NonRigidNeckBindCannotDisappearThroughGeneralInverseCancellation()
    {
        var head = Animation(Track(0));
        var headRig = Rig((7u, -1, Matrix4x4.Identity));
        var parentRig = Rig((1u, -1, Matrix4x4.Identity),
            (PspCutAnimationPlacement.NeckName, 0, Matrix4x4.CreateScale(2, 3, 4)));
        var parent = Animation(Track(0), Track(1));
        // Runtime InvertUniform transposes the 3x3 basis. The neck attachment
        // is therefore diag(4,9,16), not identity. Our Q/T-only actor bake must
        // refuse that substantive affine transform, not silently remove it.
        var error = Assert.Throws<InvalidDataException>(() => PspCutAnimationPlacement.Compose(head, headRig, Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), parentRig, parent, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("rigid transform", error.Message);
    }

    [Fact]
    public void MissingParentNeckAndIncompleteParentContextReject()
    {
        var source = Animation(Track(0));
        var rig = Rig((1u, -1, Matrix4x4.Identity));
        Assert.Throws<InvalidDataException>(() => PspCutAnimationPlacement.Compose(source, rig, Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), rig, source, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => PspCutAnimationPlacement.Compose(source, rig, Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), rig, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => PspCutAnimationPlacement.Compose(source, Rig((1u, 0, Matrix4x4.Identity)), Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationIsObservedDuringPortableSampling()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PspCutAnimationPlacement.Compose(
            Animation(Track(0)), Rig((1u, -1, Matrix4x4.Identity)), Track(0),
            new PspCutAnimationCatalog.Segment(0, 10, 12),
            cancellationToken: cancellation.Token));
    }

    [Fact]
    public void InvalidInverseBindRejectsEvenWhenAnimationChannelsAreFinite()
    {
        var singular = new Matrix4x4();
        var nan = Matrix4x4.Identity;
        nan.M41 = float.NaN;
        foreach (var inverse in new[] { singular, nan })
        {
            Assert.Throws<InvalidDataException>(() => PspCutAnimationPlacement.Compose(Animation(Track(0)), Rig((1u, -1, inverse)), Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void InvertibleNonRigidBindIsPreservedRatherThanRejectedOrNormalized()
    {
        var inverse = Matrix4x4.CreateScale(2, 3, 4);
        var rig = Rig((1u, -1, inverse));
        var result = PspCutAnimationPlacement.Compose(Animation(Track(0)), rig, Track(0), new PspCutAnimationCatalog.Segment(0, 10, 12), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(inverse, rig.Bones[0].InverseBindMatrix);
        Assert.Equal(Quaternion.Identity, result.BoneTracks[0].RotationKeys[0].Rotation);
    }

    [Fact]
    public void LargeGlobalTime_QuarterProbeUsesItsActualRepresentableTime()
    {
        const float start = 1000;
        var end = MathF.BitIncrement(MathF.BitIncrement(start));
        var source = Animation(Track(0, [], [new SkaTranslationKey(start, Vector3.Zero)]));
        var world = Track(0, [new SkaRotationKey(start, Quaternion.Identity)],
            [new SkaTranslationKey(start, Vector3.Zero), new SkaTranslationKey(end, new Vector3(100, 200, 300))]);
        var result = PspCutAnimationPlacement.Compose(source, Rig((1u, -1, Matrix4x4.Identity)), world, new PspCutAnimationCatalog.Segment(0, start, end), cancellationToken: TestContext.Current.CancellationToken);
        // There is only one representable global time inside this interval.
        // An ideal quarter-time rounds onto an endpoint; it must not force
        // impossible subdivision against a value evaluated at another time.
        Assert.Equal(2, result.BoneTracks[0].RotationKeys.Length);
        var middle = MathF.BitIncrement(start);
        AssertPose(SampleSource(world, middle), SamplePortable(result.BoneTracks[0], middle - start));
    }

    [CorpusFact]
    public void EveryContextOwnedRemixClip_ComposesWithoutLosingTracksOrChangingRig()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, Build, "PSP_GAME", "USRDIR", "datap", "cutscenes");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);
        var failures = new List<string>();
        var noDomain = new List<string>();
        long composed = 0, heads = 0, missingContext = 0, keys = 0;
        foreach (var file in files)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            using var backend = new BackendLifetime(ArchiveAssetBackend.TryOpenIncludingCut(file)!);
            if (!PspCutObjectMotionCatalog.TryRead(backend.Value, out var motion) || motion == null)
            {
                if (PspCutAnimationCatalog.TryRead(backend.Value, out var known) && known?.Clips.Count > 0)
                {
                    noDomain.Add(Path.GetFileName(file));
                }

                continue;
            }

            var map = motion.AnimationCatalog;
            var rigs = new Dictionary<uint, Ps2Skeleton>();

            Ps2Skeleton LoadRig(PspCutSkinRigResolver.Binding owner)
            {
                if (!rigs.TryGetValue(owner.SkeletonNameChecksum, out var rig))
                {
                    var entry = backend.Value.Entries.Single(candidate => candidate.Offset == owner.SkeletonOffset);
                    Assert.True(PspCutSkeletonFile.TryParse(backend.Value.ReadEntryBytes(entry), out rig));
                    rigs.Add(owner.SkeletonNameChecksum, rig);
                }

                return rig;
            }

            foreach (var clip in map.Clips)
            {
                if (!PspCutAnimationImport.TryGetPlacement(motion, clip, out var world, out var parentClip))
                {
                    missingContext++;
                    continue;
                }

                try
                {
                    var rig = LoadRig(clip.Owner);
                    var source = PspCutAnimationCatalog.DecodeGlobal(map, clip, rig.Bones.Length);
                    var parentRig = parentClip == null ? null : LoadRig(parentClip.Owner);
                    var parent = parentClip == null
                        ? null
                        : PspCutAnimationCatalog.DecodeGlobal(map, parentClip, parentRig!.Bones.Length);
                    var result = PspCutAnimationPlacement.Compose(source, rig, world!, clip.Segment,
                        parentRig, parent, true, TestContext.Current.CancellationToken);
                    Assert.Equal(source.BoneTracks.Length, result.BoneTracks.Length);
                    Assert.Equal(clip.Segment.EndTime - clip.Segment.StartTime, result.Duration);
                    var native = Assert.IsType<PspNativePoseAnimation>(result.NativePspPose);
                    Assert.Equal(rig.Bones.Select(bone => bone.ParentIndex), native.Parents);
                    foreach (var time in new[]
                             {
                                 0f, MathF.BitIncrement(0), result.Duration / 2,
                                 MathF.BitDecrement(result.Duration), result.Duration
                             })
                    {
                        Assert.Equal(rig.Bones.Length, native.Evaluate(time).Length);
                    }

                    foreach (var track in result.BoneTracks)
                    {
                        Assert.Equal(0, track.RotationKeys[0].Time);
                        Assert.Equal(result.Duration, track.RotationKeys[^1].Time);
                        Assert.Equal(0, track.TranslationKeys[0].Time);
                        Assert.Equal(result.Duration, track.TranslationKeys[^1].Time);
                        keys += track.RotationKeys.Length + track.TranslationKeys.Length;
                    }

                    composed++;
                    if (parentClip != null)
                    {
                        heads++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"{Path.GetFileName(file)}::{clip.Entry.Name}: {ex.Message}");
                }
            }
        }

        output.WriteLine(
            $"Composed {composed}, heads {heads}, unavailable context {missingContext}, keys {keys}; no OBA domain: {string.Join(", ", noDomain)}");
        Assert.True(failures.Count == 0,
            $"{failures.Count} composition failures: " + string.Join(Environment.NewLine, failures.Take(30)));
        Assert.Empty(noDomain);
        Assert.Equal(0, missingContext);
        Assert.Equal(4629, composed);
        Assert.Equal(1757, heads);
    }

    private static SkaAnimation Animation(params SkaBoneTrack[] tracks)
    {
        return new SkaAnimation
        {
            Version = 1,
            Flags = 0x06919000,
            Duration = 12,
            BoneTracks = tracks
        };
    }

    private static SkaBoneTrack Track(int index, SkaRotationKey[]? q = null, SkaTranslationKey[]? t = null)
    {
        return new SkaBoneTrack
        {
            BoneIndex = index,
            RotationKeys = q ?? [new SkaRotationKey(10, Quaternion.Identity)],
            TranslationKeys = t ?? [new SkaTranslationKey(10, Vector3.Zero)]
        };
    }

    private static Ps2Skeleton Rig(params (uint Name, int Parent, Matrix4x4 Inverse)[] bones)
    {
        return new Ps2Skeleton
        {
            Version = 2,
            Flags = 0,
            Bones = bones.Select(bone => new Ps2Bone
            {
                NameChecksum = bone.Name,
                ParentIndex = bone.Parent,
                ParentChecksum = bone.Parent < 0 ? 0 : bones[bone.Parent].Name,
                FlipChecksum = 0,
                LocalRotation = Quaternion.Identity,
                LocalTranslation = Vector3.Zero,
                InverseBindMatrix = bone.Inverse
            }).ToArray()
        };
    }

    private static Matrix4x4 SampleSource(SkaBoneTrack track, float time)
    {
        return Sample(track, time, false);
    }

    private static Matrix4x4 SamplePortable(SkaBoneTrack track, float time)
    {
        return Sample(track, time, true);
    }

    private static Matrix4x4 Sample(SkaBoneTrack track, float time, bool spherical)
    {
        var q = Quaternion.Identity;
        if (track.RotationKeys.Length > 0)
        {
            var end = Array.FindIndex(track.RotationKeys, key => key.Time >= time);
            if (end < 0)
            {
                q = Quaternion.Normalize(track.RotationKeys[^1].Rotation);
            }
            else if (end == 0)
            {
                q = Quaternion.Normalize(track.RotationKeys[0].Rotation);
            }
            else
            {
                var a = track.RotationKeys[end - 1];
                var b = track.RotationKeys[end];
                var f = (time - a.Time) / (b.Time - a.Time);
                q = spherical
                    ? Quaternion.Slerp(a.Rotation, b.Rotation, f)
                    : Quaternion.Lerp(a.Rotation, b.Rotation, f);
            }
        }

        var next = Array.FindIndex(track.TranslationKeys, key => key.Time >= time);
        var t = next < 0 ? track.TranslationKeys[^1].Translation : track.TranslationKeys[next].Translation;
        if (next > 0)
        {
            var a = track.TranslationKeys[next - 1];
            var b = track.TranslationKeys[next];
            t = Vector3.Lerp(a.Translation, b.Translation, (time - a.Time) / (b.Time - a.Time));
        }

        return Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
    }

    private static void AssertPose(Matrix4x4 expected, Matrix4x4 actual)
    {
        Assert.InRange(Vector3.Distance(expected.Translation, actual.Translation), 0, 0.003f);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            Assert.InRange(
                Vector3.Distance(Vector3.TransformNormal(axis, expected), Vector3.TransformNormal(axis, actual)), 0,
                0.0003f);
        }
    }

    private sealed class BackendLifetime(ArchiveAssetBackend value) : IDisposable
    {
        internal ArchiveAssetBackend Value { get; } = value;

        public void Dispose()
        {
            Value.FileSystem.Dispose();
        }
    }
}
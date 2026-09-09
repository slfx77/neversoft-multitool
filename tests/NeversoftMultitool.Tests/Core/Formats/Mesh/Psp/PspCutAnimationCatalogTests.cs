using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public class PspCutAnimationCatalogTests(TestPaths paths, ITestOutputHelper output)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Fact]
    public void Peach_ExactCameraIndicesSelectBothRigsWithoutOfferingOtherCharacters()
    {
        using var fixture = Open("at_peachsceneprt1.cut.psp");
        Assert.True(PspCutAnimationCatalog.TryRead(fixture.Backend, out var map));
        Assert.NotNull(map);
        Assert.Equal(11, map.Segments.Count);
        Assert.Equal(88, map.Clips.Count);
        var body = fixture.Backend.Entries.Single(entry =>
            entry.Crc == 0xB2B6F5AE && entry.Name.EndsWith(".skin.psp", StringComparison.Ordinal));
        var probes = PspCutAnimationCatalog.FindForCharacter(
            new ArchiveAssetSource(fixture.Backend, body), 50, TestContext.Current.CancellationToken);
        Assert.Equal(11, probes.Count);
        Assert.Equal(Enumerable.Range(0, 11), probes.Select(probe => probe.PspCutSegmentIndex!.Value));
        Assert.All(probes, probe => Assert.True(probe.MatchesSkeleton));
        Assert.Equal(0xB2B6F5B8u, ((ArchiveAssetSource)probes[1].Source).Entry.Crc);
        Assert.InRange(probes[1].DurationSec, 2.16f, 2.17f);
    }

    [Fact]
    public void Au5B_MissingInitialObjectSlotDoesNotHideLaterSegments()
    {
        using var fixture = Open("au_5_b.cut.psp");
        Assert.True(PspCutAnimationCatalog.TryRead(fixture.Backend, out var map));
        Assert.NotNull(map);
        var hawk = map.Clips.Where(clip => clip.Owner.SkinNameChecksum == 0x5E9F5D28).ToArray();
        Assert.NotEmpty(hawk);
        Assert.DoesNotContain(hawk, clip => clip.Segment.Index == 0);
        Assert.All(hawk, clip => Assert.Equal(
            unchecked(0x5E9F5D28u + 10u * (uint)clip.Segment.Index), clip.Entry.Crc));
    }

    [Fact]
    public void Rebase_ClampsAndInterpolatesTheGlobalWindowWithoutChangingItsDuration()
    {
        var animation = CreateAnimation(
            [
                new SkaRotationKey(0, Quaternion.Identity),
                new SkaRotationKey(4, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI))
            ],
            [new SkaTranslationKey(0, Vector3.Zero), new SkaTranslationKey(4, new Vector3(8, 4, 0))]);
        var result = PspCutAnimationCatalog.Rebase(animation, new PspCutAnimationCatalog.Segment(1, 1, 3));
        Assert.Equal(2, result.Duration);
        var track = Assert.Single(result.BoneTracks);
        Assert.Equal([0f, 2f], track.RotationKeys.Select(key => key.Time));
        Assert.Equal([0f, 2f], track.TranslationKeys.Select(key => key.Time));
        Assert.Equal(new Vector3(2, 1, 0), track.TranslationKeys[0].Translation);
        Assert.Equal(new Vector3(6, 3, 0), track.TranslationKeys[1].Translation);
        Assert.InRange(Math.Abs(Quaternion.Dot(track.RotationKeys[0].Rotation,
            Quaternion.Lerp(animation.BoneTracks[0].RotationKeys[0].Rotation,
                animation.BoneTracks[0].RotationKeys[1].Rotation, 0.25f))), 0.99999f, 1.00001f);
    }

    [Fact]
    public void Rebase_EmptyRotationIsLiteralIdentityAndAuthoredZeroTranslationIsNotDropped()
    {
        var result = PspCutAnimationCatalog.Rebase(
            CreateAnimation([], [new SkaTranslationKey(5, Vector3.Zero)]), new PspCutAnimationCatalog.Segment(2, 5, 7));
        var track = Assert.Single(result.BoneTracks);
        Assert.Equal(2, track.RotationKeys.Length);
        Assert.All(track.RotationKeys, key => Assert.Equal(Quaternion.Identity, key.Rotation));
        Assert.Equal(2, track.TranslationKeys.Length);
        Assert.All(track.TranslationKeys, key => Assert.Equal(Vector3.Zero, key.Translation));
    }

    [Fact]
    public void Rebase_EmptyTranslationAndNonmonotonicKeysReject()
    {
        Assert.Throws<InvalidDataException>(() => PspCutAnimationCatalog.Rebase(
            CreateAnimation([], []), new PspCutAnimationCatalog.Segment(0, 0, 1)));
        Assert.Throws<InvalidDataException>(() => PspCutAnimationCatalog.Rebase(
            CreateAnimation([], [new SkaTranslationKey(1, Vector3.Zero), new SkaTranslationKey(1, Vector3.One)]),
            new PspCutAnimationCatalog.Segment(0, 0, 2)));
    }

    [CorpusFact]
    public void AllPhysicalRemixCuts_ExactCameraDomainOwnsEverySupportedLocalClip()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, Build,
            "PSP_GAME", "USRDIR", "datap", "cutscenes");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);
        var failures = new List<string>();
        long clips = 0, bones = 0, q = 0, t = 0;
        var mapCount = 0;
        foreach (var file in files)
        {
            using var fixture = OpenPath(file);
            Assert.True(PspCutSkinRigResolver.TryRead(fixture.Backend, out var rigs));
            if (rigs!.Bindings.Count == 0)
            {
                continue;
            }

            if (!PspCutAnimationCatalog.TryRead(fixture.Backend, out var map) || map == null)
            {
                failures.Add($"{Path.GetFileName(file)}: catalog rejected");
                continue;
            }

            mapCount++;
            foreach (var clip in map.Clips)
            {
                try
                {
                    var skeletonEntry = fixture.Backend.Entries.Single(entry =>
                        entry.Offset == clip.Owner.SkeletonOffset);
                    var skeleton = SkeletonFile.Parse(fixture.Backend.ReadEntryBytes(skeletonEntry));
                    var animation = PspCutAnimationCatalog.Decode(map, clip, skeleton.Bones.Length);
                    Assert.InRange(animation.Duration, 0, 600);
                    Assert.All(animation.BoneTracks, track =>
                    {
                        Assert.NotEmpty(track.RotationKeys);
                        Assert.NotEmpty(track.TranslationKeys);
                        Assert.All(track.RotationKeys, key => Assert.InRange(key.Time, 0, animation.Duration));
                        Assert.All(track.TranslationKeys, key => Assert.InRange(key.Time, 0, animation.Duration));
                    });
                    clips++;
                    bones += animation.BoneTracks.Length;
                    q += animation.BoneTracks.Sum(track => track.RotationKeys.Length);
                    t += animation.BoneTracks.Sum(track => track.TranslationKeys.Length);
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(file)}::{clip.Entry.Name}: {ex.Message}");
                }
            }
        }

        output.WriteLine($"{mapCount} catalogs, {clips} clips, {bones} tracks, {q} rebased Q / {t} rebased T");
        Assert.True(failures.Count == 0,
            $"{failures.Count} failures: " + string.Join(Environment.NewLine, failures.Take(20)));
        Assert.Equal(4629, clips);
    }

    private static SkaAnimation CreateAnimation(SkaRotationKey[] q, SkaTranslationKey[] t)
    {
        return new SkaAnimation
        {
            Version = 1,
            Flags = 0x06919000,
            Duration = 10,
            BoneTracks = [new SkaBoneTrack { BoneIndex = 0, RotationKeys = q, TranslationKeys = t }]
        };
    }

    private Fixture Open(string name)
    {
        var path = paths.FindSampleFile(Build, name);
        Assert.SkipWhen(path == null, "Remix fixture unavailable");
        return OpenPath(path);
    }

    private static Fixture OpenPath(string path)
    {
        return new Fixture(ArchiveAssetBackend.TryOpenIncludingCut(path)
                           ?? throw new InvalidDataException("Invalid fixture CUT"));
    }

    private sealed class Fixture(ArchiveAssetBackend backend) : IDisposable
    {
        public ArchiveAssetBackend Backend { get; } = backend;

        public void Dispose()
        {
            Backend.FileSystem.Dispose();
        }
    }
}
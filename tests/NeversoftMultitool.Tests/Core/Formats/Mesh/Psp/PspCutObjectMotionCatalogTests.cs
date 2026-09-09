using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspCutObjectMotionCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const uint Body = 0x10203040;
    private const uint Other = 0x99887766;
    private const uint Rig = 0x50607080;
    private const uint ObaExtension = 0x2E4BF21B;
    private static readonly PspCutAnimationCatalog.Segment SecondSegment = new(1, 2, 3);

    [Fact]
    public async Task ReusableMap_CachesOneSegmentAndTrackAcrossConcurrentObjectRequests()
    {
        using var fixture = Open(Members());
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.NotNull(map);
        Assert.Same(fixture.Backend, map.SourceBackend);
        Assert.Same(fixture.Backend, map.AnimationCatalog.SkinRigs.SourceBackend);
        Assert.False(map.Owners[Body].IsHead);
        Assert.Null(map.Owners[Body].ParentBodyObjectKey);
        var segments = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            Assert.True(PspCutObjectMotionCatalog.TryReadSegment(map, 1, out var segment));
            return segment;
        }, TestContext.Current.CancellationToken)));
        Assert.All(segments, segment => Assert.Same(segments[0], segment));
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body, out var track));
        Assert.Same(segments[0]!.Tracks[Body], track);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Other, out _));
        Assert.False(PspCutObjectMotionCatalog.TryReadSegment(map, -1, out _));
        Assert.False(PspCutObjectMotionCatalog.TryReadSegment(map, 2, out _));
    }

    [Fact]
    public void LazyMap_RetainsAuthenticatedPhysicalRangeWhenPublicEntryMetadataChanges()
    {
        using var fixture = Open(Members());
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        var first = fixture.Backend.Entries.Single(entry => entry.Crc == 0 && entry.Name.EndsWith(".oba", StringComparison.Ordinal));
        var second = fixture.Backend.Entries.Single(entry => entry.Crc == 1 && entry.Name.EndsWith(".oba", StringComparison.Ordinal));
        second.Offset = first.Offset;
        second.Size = first.Size;
        second.Crc = 0;
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(map!, SecondSegment, Body, out var track));
        Assert.Equal(2, track!.RotationKeys[0].Time);
    }

    [Fact]
    public void MalformedSegment_DoesNotPoisonAnotherSegmentOrLeakAcrossBackendMaps()
    {
        var members = Members();
        WriteU32(members[6].Payload, 0, 2);
        using var malformed = Open(members);
        using var valid = Open(Members());
        Assert.True(PspCutObjectMotionCatalog.TryRead(malformed.Backend, out var badMap));
        Assert.True(PspCutObjectMotionCatalog.TryRead(valid.Backend, out var goodMap));
        Assert.False(PspCutObjectMotionCatalog.TryReadSegment(badMap!, 1, out _));
        Assert.False(PspCutObjectMotionCatalog.TryReadSegment(badMap!, 1, out _));
        Assert.True(PspCutObjectMotionCatalog.TryReadSegment(badMap!, 0, out _));
        Assert.True(PspCutObjectMotionCatalog.TryReadSegment(goodMap!, 1, out _));
        Assert.NotSame(badMap!.SourceBackend, goodMap!.SourceBackend);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ExactLocalHeadParent_IsOrderIndependentAndNeverAuthorizesOwnHeadOba(int version)
    {
        var members = Members();
        members[0] = members[0] with
        {
            Payload = BuildCif(version,
                new Declaration(Body + 1, "InternalSkinnedHead", Rig + 1),
                new Declaration(Body, "InternalSkinnedModel", Rig))
        };
        members.Add(new Member(Body + 1, 0xFD8697E1, [3]));
        members.Add(new Member(Rig + 1, 0xEDD8D75F, [4]));
        members[6] = new Member(1, ObaExtension, BuildOba(0x17111000, 3,
            Track(Body + 1, [120, 180], [120, 180]), Track(Body, [120, 180], [120, 180])));
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        var head = map!.Owners[Body + 1];
        Assert.True(head.IsHead);
        Assert.Equal(Body, head.ParentBodyObjectKey);
        Assert.Equal(Rig + 1, head.SkinRig.SkeletonNameChecksum);
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body, out _));
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body + 1, out _));
    }

    [Theory]
    [InlineData("missingDeclaration")]
    [InlineData("missingSkin")]
    [InlineData("missingRig")]
    [InlineData("external")]
    [InlineData("head")]
    [InlineData("ancestor")]
    public void UnsupportedParent_KeepsHeadMetadataButNeverGuessesALocalBody(string mutation)
    {
        var members = Members();
        var declarations = new List<Declaration>
        {
            new(Body + 1, "InternalSkinnedHead", Rig + 1), new(Body, "InternalSkinnedModel", Rig)
        };
        switch (mutation)
        {
            case "missingDeclaration": declarations.RemoveAt(1); break;
            case "missingSkin": members.RemoveAt(1); break;
            case "missingRig": members.RemoveAt(2); break;
            case "external": declarations[1] = new Declaration(Body, "ExternalSkinnedModel", Rig); break;
            case "head": declarations[1] = new Declaration(Body, "InternalSkinnedHead", Rig); break;
            case "ancestor": declarations.Add(new Declaration(Body - 1, "InternalModel", Rig)); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        members[0] = members[0] with { Payload = BuildCif(2, declarations.ToArray()) };
        members.Add(new Member(Body + 1, 0xFD8697E1, [3]));
        members.Add(new Member(Rig + 1, 0xEDD8D75F, [4]));
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.True(map!.Owners[Body + 1].IsHead);
        Assert.Null(map.Owners[Body + 1].ParentBodyObjectKey);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body, out _));
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body + 1, out _));
    }

    [Theory]
    [InlineData("InternalSkinnedHead")]
    [InlineData("ExternalSkinnedModel")]
    [InlineData("InternalModel")]
    public void BodyWithAnyDeclaredPredecessor_CannotBypassRuntimeParentComposition(string parentType)
    {
        var members = Members();
        members[0] = members[0] with
        {
            Payload = BuildCif(2,
                new Declaration(Body, "InternalSkinnedModel", Rig), new Declaration(Body - 1, parentType, Rig))
        };
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.DoesNotContain(Body, map!.Owners.Keys);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, SecondSegment, Body, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacementOwnership_RequiresAnExactSameSegmentParentClipAndRejectsForeignRecords(bool hasParentClip)
    {
        var members = Members();
        members[0] = members[0] with
        {
            Payload = BuildCif(2,
                new Declaration(Body, "InternalSkinnedModel", Rig),
                new Declaration(Body + 1, "InternalSkinnedHead", Rig + 1))
        };
        members.Add(new Member(Body + 1, 0xFD8697E1, [3]));
        members.Add(new Member(Rig + 1, 0xEDD8D75F, [4]));
        // This is the metadata gate, not SKA decoding. Valid platform payloads
        // suffice: TryGetPlacement authenticates ownership before any decoding.
        members.Add(new Member(Body, 0xEAB51346, BuildCamera(0, 60, 1)));
        members.Add(new Member(Body + 11, 0xEAB51346, BuildCamera(120, 180, 3)));
        if (hasParentClip)
        {
            members.Add(new Member(Body + 10, 0xEAB51346, BuildCamera(120, 180, 3)));
        }

        using var fixture = Open(members);
        using var foreign = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.True(PspCutObjectMotionCatalog.TryRead(foreign.Backend, out var foreignMap));
        var body = map!.AnimationCatalog.Clips.Single(clip =>
            clip.Owner.SkinNameChecksum == Body && clip.Segment.Index == 0);
        Assert.True(PspCutAnimationImport.TryGetPlacement(map, body, out var bodyWorld, out var noParent));
        Assert.NotNull(bodyWorld);
        Assert.Null(noParent);
        var head = map.AnimationCatalog.Clips.Single(clip => clip.Owner.SkinNameChecksum == Body + 1);
        Assert.Equal(hasParentClip, PspCutAnimationImport.TryGetPlacement(map, head, out var world, out var parent));
        if (hasParentClip)
        {
            Assert.NotNull(world);
            Assert.Equal(Body, parent!.Owner.SkinNameChecksum);
            Assert.Equal(1, parent.Segment.Index);
        }
        else
        {
            Assert.Null(world);
            Assert.Null(parent);
        }

        Assert.False(PspCutAnimationImport.TryGetPlacement(map, body with { }, out _, out _));
        var foreignBody = foreignMap!.AnimationCatalog.Clips.Single(clip =>
            clip.Owner.SkinNameChecksum == Body && clip.Segment.Index == 0);
        Assert.False(PspCutAnimationImport.TryGetPlacement(map, foreignBody, out _, out _));
    }

    [Theory]
    [InlineData(0x17111000u)]
    [InlineData(0x17111100u)]
    [InlineData(0x17511000u)]
    [InlineData(0x17511100u)]
    public void KnownProfiles_SelectObjectNameNotTrackOrdinalAndRetainGlobalTimes(uint flags)
    {
        var members = Members(flags);
        (members[5], members[6]) = (members[6], members[5]);
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out var track));
        Assert.NotNull(track);
        Assert.Equal(1, track.BoneIndex); // deliberately not the first OBA track
        Assert.Equal(Body, track.BoneNameChecksum);
        Assert.Equal([2f, 3f], track.RotationKeys.Select(key => key.Time));
        Assert.Equal([2f, 3f], track.TranslationKeys.Select(key => key.Time));
        Assert.Equal(new Vector3(7, 8, 9), track.TranslationKeys[0].Translation);
        Assert.Equal(-0.5f, track.RotationKeys[0].Rotation.X); // shared IR conjugation, no extra flip
    }

    [Fact]
    public void StaticAndEarlyTailTracks_AreReturnedWithoutExtendingOrRebasingTheirKeys()
    {
        var members = Members();
        members[6] = new Member(1, ObaExtension, BuildOba(0x17111000, 3,
            Track(Other, [120, 180], [120, 180]), Track(Body, [120], [120, 121])));
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out var track));
        Assert.Equal(2f, Assert.Single(track!.RotationKeys).Time);
        Assert.Equal([2f, 121 / 60f], track.TranslationKeys.Select(key => key.Time));
    }

    [Theory]
    [InlineData(182, 182)] // authored tail beyond CAM, not a two-tick allowlist
    [InlineData(240, 240)]
    [InlineData(240, 180)] // duration can outlive every authored key
    [InlineData(150, 150)] // the whole OBA can finish early and hold its pose
    public void IndependentObaDuration_PreservesEndpointInterpolationAndEarlyHolds(int durationTicks, int lastTick)
    {
        var members = Members();
        var data = BuildOba(0x17111000, durationTicks / 60f,
            Track(Body, [120, checked((ushort)lastTick)], [120, checked((ushort)lastTick)]));
        // One object's aligned stream starts at 36: two Q keys then two T keys.
        // Change both last values so clipping away an out-of-window key, holding
        // the first key, or rescaling to the OBA duration cannot pass this test.
        WriteFloat(data, 36 + 16 + 4, 0.25f);
        WriteFloat(data, 36 + 3 * 16 + 4, 67f);
        members[6] = new Member(1, ObaExtension, data);
        using var fixture = Open(members);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(map!, SecondSegment, Body, out var track));
        Assert.NotNull(track);
        Assert.Equal([2f, lastTick / 60f], track.RotationKeys.Select(key => key.Time));
        Assert.Equal([2f, lastTick / 60f], track.TranslationKeys.Select(key => key.Time));
        Assert.Equal(SecondSegment, map!.AnimationCatalog.Segments[1]);

        var windowed = PspCutAnimationCatalog.Rebase(new SkaAnimation
        {
            Version = 1,
            Flags = 0x17111000,
            Duration = durationTicks / 60f,
            BoneTracks = [track]
        }, SecondSegment);
        Assert.Equal(1f, windowed.Duration);
        var result = Assert.Single(windowed.BoneTracks);
        Assert.Equal(1f, result.RotationKeys[^1].Time);
        Assert.Equal(1f, result.TranslationKeys[^1].Time);
        var fraction = Math.Clamp(1f / (lastTick / 60f - 2f), 0, 1);
        var expectedQ = Quaternion.Normalize(Quaternion.Lerp(track.RotationKeys[0].Rotation,
            track.RotationKeys[1].Rotation, fraction));
        Assert.InRange((expectedQ - result.RotationKeys[^1].Rotation).Length(), 0, 0.000001f);
        Assert.InRange(Vector3.Distance(new Vector3(7 + 60 * fraction, 8, 9),
            result.TranslationKeys[^1].Translation), 0, 0.00001f);
        Assert.Equal(lastTick / 60f, track.TranslationKeys[^1].Time); // source never trimmed
    }

    [Theory]
    [InlineData("InternalSkinnedHead")]
    [InlineData("ExternalSkinnedModel")]
    [InlineData("InternalModel")]
    public void NonbodyDeclarations_DoNotReceiveTheirOwnObaTrack(string type)
    {
        using var fixture = Open(Members(type: type));
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out var track));
        Assert.Null(track);
    }

    [Fact]
    public void UnownedNameOrForeignWindow_CannotBorrowACompatibleObjectTrack()
    {
        using var fixture = Open(Members());
        foreach (var key in new[] { 0u, Other, Body + 10 })
        {
            Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(
                fixture.Backend, SecondSegment, key, out _));
        }

        foreach (var segment in new PspCutAnimationCatalog.Segment[]
                     { new(-1, 2, 3), new(2, 2, 3), new(0, 2, 3), new(1, 1, 3), new(1, 2, 4) })
        {
            Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(fixture.Backend, segment, Body, out _));
        }
    }

    [Theory]
    [InlineData(".cut.ps2")]
    [InlineData(".cut")]
    public void OtherContainerPlatforms_AreNotAuthenticatedAsPsp(string suffix)
    {
        using var fixture = Open(Members(), suffix);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out _));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("gap")]
    [InlineData("extra")]
    public void ObaNumericDomain_MustMatchTheEntireCameraDomain(string mutation)
    {
        var members = Members();
        switch (mutation)
        {
            case "missing": members.RemoveAt(5); break;
            case "duplicate": members[5] = members[5] with { Key = 1 }; break;
            case "gap": members[5] = members[5] with { Key = 2 }; break;
            case "extra": members.Add(members[5] with { Key = 2 }); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        using var fixture = Open(members);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out _));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("unknownFlags")]
    [InlineData("cameraFlags")]
    [InlineData("partialFlags")]
    [InlineData("shortDuration")]
    [InlineData("negativeDuration")]
    [InlineData("infiniteDuration")]
    [InlineData("nanDuration")]
    [InlineData("customEvents")]
    [InlineData("hugeObjectCount")]
    [InlineData("hugeKeyCount")]
    [InlineData("countMismatch")]
    [InlineData("zeroName")]
    [InlineData("duplicateNames")]
    [InlineData("missingOwner")]
    [InlineData("emptyQ")]
    [InlineData("emptyT")]
    [InlineData("wrongStart")]
    [InlineData("afterOwnDurationQ")]
    [InlineData("afterOwnDurationT")]
    [InlineData("duplicateTimes")]
    [InlineData("reversedTimes")]
    [InlineData("nonfiniteQ")]
    [InlineData("overflowQ")]
    [InlineData("nonfiniteT")]
    [InlineData("alignment")]
    [InlineData("keyPadding")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public void MalformedSelectedOba_RejectsWithoutReturningAPartialTrack(string mutation)
    {
        var members = Members();
        var data = members[6].Payload.ToArray();
        switch (mutation)
        {
            case "version": WriteU32(data, 0, 2); break;
            case "unknownFlags": WriteU32(data, 4, 0x17111001); break;
            case "cameraFlags": WriteU32(data, 4, 0x18111000); break;
            case "partialFlags": WriteU32(data, 4, 0x17191000); break;
            case "shortDuration": WriteFloat(data, 8, 179 / 60f); break;
            case "negativeDuration": WriteFloat(data, 8, -1); break;
            case "infiniteDuration": WriteFloat(data, 8, float.PositiveInfinity); break;
            case "nanDuration": WriteFloat(data, 8, float.NaN); break;
            case "customEvents": WriteU32(data, 24, 1); break;
            case "hugeObjectCount": WriteU32(data, 12, uint.MaxValue); break;
            case "hugeKeyCount": WriteU32(data, 16, uint.MaxValue); break;
            case "countMismatch": data[36] = 3; break;
            case "zeroName": WriteU32(data, 28, 0); break;
            case "duplicateNames": WriteU32(data, 28, Body); break;
            case "missingOwner": WriteU32(data, 32, Body + 1); break;
            case "emptyQ": data = BuildOba(0x17111000, 3, Track(Body, [], [120, 180])); break;
            case "emptyT": data = BuildOba(0x17111000, 3, Track(Body, [120, 180], [])); break;
            case "wrongStart": data = BuildOba(0x17111000, 3, Track(Body, [0, 180], [120, 180])); break;
            case "afterOwnDurationQ": data = BuildOba(0x17111000, 3, Track(Body, [120, 181], [120, 180])); break;
            case "afterOwnDurationT": data = BuildOba(0x17111000, 3, Track(Body, [120, 180], [120, 181])); break;
            case "duplicateTimes": data = BuildOba(0x17111000, 3, Track(Body, [120, 120], [120, 180])); break;
            case "reversedTimes": data = BuildOba(0x17111000, 3, Track(Body, [120, 119], [120, 180])); break;
            case "nonfiniteQ": WriteFloat(data, 44, float.NaN); break;
            case "overflowQ": WriteFloat(data, 44, float.MaxValue); break;
            case "nonfiniteT": WriteFloat(data, 108, float.NegativeInfinity); break;
            case "alignment":
                data = BuildOba(0x17111000, 3, Track(Body, [120, 180], [120, 180]));
                data[34] = 1;
                break;
            case "keyPadding": data[42] = 1; break;
            case "truncated": data = data[..^1]; break;
            case "trailing": data = [.. data, 0]; break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        members[6] = new Member(1, ObaExtension, data);
        using var fixture = Open(members);
        Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(
            fixture.Backend, SecondSegment, Body, out var track));
        Assert.Null(track);
    }

    [Theory]
    [InlineData("at_peachsceneprt1.cut.psp", 11, 165)]
    [InlineData("au_5.cut.psp", 24, 696)]
    public void RealBodyAndHead_JoinExactPhysicalNamesAndRetainEveryGlobalWindow(
        string file, int expectedSegments, int expectedTracks)
    {
        using var fixture = OpenReal(file);
        Assert.True(PspCutObjectMotionCatalog.TryRead(fixture.Backend, out var map));
        Assert.NotNull(map);
        Assert.Equal(expectedSegments, map.AnimationCatalog.Segments.Count);
        Assert.False(map.Owners[0xB2B6F5AE].IsHead);
        Assert.True(map.Owners[0xB2B6F5AF].IsHead);
        Assert.Equal(0xB2B6F5AEu, map.Owners[0xB2B6F5AF].ParentBodyObjectKey);
        var trackCount = 0;
        foreach (var window in map.AnimationCatalog.Segments)
        {
            Assert.True(PspCutObjectMotionCatalog.TryReadSegment(map, window.Index, out var segment));
            trackCount += segment!.Tracks.Count;
            Assert.True(PspCutObjectMotionCatalog.TryReadObjectTrack(map, window, 0xB2B6F5AE, out var body));
            Assert.Equal(window.StartTime, body!.RotationKeys[0].Time);
            Assert.Equal(window.EndTime, body.RotationKeys[^1].Time);
            Assert.Equal(window.StartTime, body.TranslationKeys[0].Time);
            Assert.Equal(window.EndTime, body.TranslationKeys[^1].Time);
            Assert.False(PspCutObjectMotionCatalog.TryReadObjectTrack(map, window, 0xB2B6F5AF, out _));
        }

        Assert.Equal(expectedTracks, trackCount);
        if (file == "au_5.cut.psp")
        {
            Assert.True(PspCutObjectMotionCatalog.TryReadSegment(map, 9, out var segment));
            var early = segment!.Tracks[0x22DA7C7F];
            Assert.Equal([1856 / 60f, 1858 / 60f], early.RotationKeys.Select(key => key.Time));
            Assert.Equal([1856 / 60f, 1858 / 60f], early.TranslationKeys.Select(key => key.Time));
            Assert.Equal(2056 / 60f, segment.Window.EndTime);
        }
    }

    [CorpusFact]
    public void AllPhysicalObas_PinObservedProfilesNamesIndependentDurationsAndMissingCameras()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, Build, "PSP_GAME", "USRDIR", "datap", "cutscenes");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);
        var profiles = new Dictionary<uint, int>();
        var missingCameras = new List<string>();
        var mismatchedDurations = new List<string>();
        var pairedTracks = 0;
        var earlyTailTracks = 0;
        var earlyObaDurationTracks = 0;
        var mapCount = 0;
        foreach (var file in files)
        {
            using var fixture = OpenRealPath(file);
            var backend = fixture.Backend;
            var cameras = backend.Entries.Where(entry => entry.Name.EndsWith(".cam", StringComparison.Ordinal))
                .ToDictionary(entry => entry.Crc, entry => SkaFile.ParseLegacyExact(backend.ReadEntryBytes(entry)));
            var hasMap = PspCutObjectMotionCatalog.TryRead(backend, out var map);
            if (hasMap)
            {
                mapCount++;
            }

            foreach (var entry in backend.Entries.Where(entry => entry.Name.EndsWith(".oba", StringComparison.Ordinal)))
            {
                var data = backend.ReadEntryBytes(entry);
                var animation = SkaFile.ParseLegacyExact(data);
                Assert.Equal(1u, animation.Version);
                Assert.Empty(animation.CustomKeys);
                profiles[animation.Flags] = profiles.GetValueOrDefault(animation.Flags) + 1;
                Assert.NotEmpty(animation.BoneTracks);
                Assert.All(animation.BoneTracks, track =>
                {
                    Assert.NotEmpty(track.RotationKeys);
                    Assert.NotEmpty(track.TranslationKeys);
                    Assert.True(track.BoneNameChecksum.HasValue && track.BoneNameChecksum.Value != 0);
                    Assert.All(track.RotationKeys, key => Assert.InRange(key.Time, 0, animation.Duration + 0.00001f));
                    Assert.All(track.TranslationKeys,
                        key => Assert.InRange(key.Time, 0, animation.Duration + 0.00001f));
                });
                Assert.Equal(animation.BoneTracks.Length,
                    animation.BoneTracks.Select(track => track.BoneNameChecksum).Distinct().Count());
                // A separate serialized-size oracle pins canonical file-relative
                // alignment, not the broader platform parser's alternate bias.
                var namesAndCounts = 28L + animation.BoneTracks.Length
                    * ((animation.Flags & SkaFile.FlagHiResFramePointers) != 0 ? 8L : 6L);
                var streamStart = (namesAndCounts + 3) & ~3L;
                var keyCount = (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16))
                               + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20));
                Assert.Equal(streamStart + keyCount * 16, data.LongLength);
                for (var offset = namesAndCounts; offset < streamStart; offset++)
                {
                    Assert.Equal(0, data[(int)offset]);
                }

                if (!cameras.TryGetValue(entry.Crc, out var camera))
                {
                    missingCameras.Add(Path.GetFileName(file));
                    Assert.False(hasMap);
                    continue;
                }

                var cameraTrack = Assert.Single(camera.BoneTracks);
                var start = Math.Min(cameraTrack.RotationKeys[0].Time, cameraTrack.TranslationKeys[0].Time);
                var end = Math.Max(cameraTrack.RotationKeys[^1].Time, cameraTrack.TranslationKeys[^1].Time);
                var sameDuration = BitConverter.SingleToInt32Bits(animation.Duration)
                                   == BitConverter.SingleToInt32Bits(camera.Duration);
                if (!sameDuration)
                {
                    mismatchedDurations.Add(Path.GetFileName(file));
                    Assert.InRange(animation.Duration - camera.Duration, 2 / 60f - 0.00001f, 2 / 60f + 0.00001f);
                }

                foreach (var track in animation.BoneTracks)
                {
                    Assert.Equal(start, track.RotationKeys[0].Time);
                    Assert.Equal(start, track.TranslationKeys[0].Time);
                    pairedTracks++;
                    if (track.RotationKeys[^1].Time < end || track.TranslationKeys[^1].Time < end)
                    {
                        earlyTailTracks++;
                    }
                    // OBA durations can exceed CAM endpoints by two ticks.
                    // Count against integer ticks so float division/rounding
                    // cannot make an exact endpoint look like an early tail.
                    var lastTick = MathF.Round(Math.Min(track.RotationKeys[^1].Time,
                        track.TranslationKeys[^1].Time) * 60);
                    if (lastTick < MathF.Round(animation.Duration * 60))
                    {
                        earlyObaDurationTracks++;
                    }
                }

                if (hasMap)
                {
                    Assert.True(
                        PspCutObjectMotionCatalog.TryReadSegment(map!, checked((int)entry.Crc), out var segment));
                    Assert.Equal(animation.BoneTracks.Length, segment!.Tracks.Count);
                }
            }
        }

        Assert.Equal(51, mapCount);
        Assert.Equal(4, profiles.Count);
        Assert.Equal(432, profiles[0x17111000]);
        Assert.Equal(227, profiles[0x17111100]);
        Assert.Equal(16, profiles[0x17511000]);
        Assert.Equal(14, profiles[0x17511100]);
        Assert.Equal(19228, pairedTracks);
        Assert.Equal(2565, earlyTailTracks);
        // The eight additional header-relative tails are six se2_levelevent
        // objects, one se_levelevent object, and one test_character_face object
        // that actually end at CAM's endpoint despite the longer OBA header.
        Assert.Equal(2573, earlyObaDurationTracks);
        Assert.Equal(
            ["be_smallevent_wall.cut.psp", "bo_smallevent_scaffold.cut.psp", "bo_smallevent_ship.cut.psp"],
            missingCameras.Order(StringComparer.Ordinal));
        Assert.Equal(["se2_levelevent.cut.psp", "se_levelevent.cut.psp", "test_character_face.cut.psp"],
            mismatchedDurations.Order(StringComparer.Ordinal));
    }

    private static List<Member> Members(uint flags = 0x17111000, string type = "InternalSkinnedModel")
    {
        return
        [
            new Member(0, 0x508AE2F2, BuildCif(type)), new Member(Body, 0xFD8697E1, [1]),
            new Member(Rig, 0xEDD8D75F, [2]),
            new Member(0, 0x05CA1497, BuildCamera(0, 60, 1)), new Member(1, 0x05CA1497, BuildCamera(120, 180, 3)),
            new Member(0, ObaExtension,
                BuildOba(flags, 1, Track(Other, [0, 60], [0, 60]), Track(Body, [0, 60], [0, 60]))),
            new Member(1, ObaExtension,
                BuildOba(flags, 3, Track(Other, [120, 180], [120, 180]), Track(Body, [120, 180], [120, 180])))
        ];
    }

    private static ObjectTrack Track(uint name, ushort[] q, ushort[] t)
    {
        return new ObjectTrack(name, q, t);
    }

    private static byte[] BuildOba(uint flags, float duration, params ObjectTrack[] tracks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(flags);
        writer.Write(duration);
        writer.Write(tracks.Length);
        writer.Write(tracks.Sum(track => track.Q.Length));
        writer.Write(tracks.Sum(track => track.T.Length));
        writer.Write(0u);
        foreach (var track in tracks)
        {
            writer.Write(track.Name);
        }

        foreach (var track in tracks)
        {
            if ((flags & SkaFile.FlagHiResFramePointers) != 0)
            {
                writer.Write(checked((short)track.Q.Length));
                writer.Write(checked((short)track.T.Length));
            }
            else
            {
                writer.Write(checked((byte)track.Q.Length));
                writer.Write(checked((byte)track.T.Length));
            }
        }

        while ((stream.Position & 3) != 0)
        {
            writer.Write((byte)0);
        }

        foreach (var track in tracks)
        {
            foreach (var time in track.Q)
            {
                WriteKey(writer, time, new Vector3(track.Name == Body ? 0.5f : 0.25f, 0, 0));
            }
        }

        foreach (var track in tracks)
        {
            foreach (var time in track.T)
            {
                WriteKey(writer, time, track.Name == Body ? new Vector3(7, 8, 9) : Vector3.One);
            }
        }

        return stream.ToArray();
    }

    private static byte[] BuildCamera(ushort start, ushort end, float duration)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(SkaFile.FlagCameraData | SkaFile.FlagPlatform | SkaFile.FlagHiResFramePointers);
        writer.Write(duration);
        writer.Write(1u);
        writer.Write(2u);
        writer.Write(2u);
        writer.Write(0u);
        writer.Write((short)2);
        writer.Write((short)2);
        foreach (var time in new[] { start, end, start, end })
        {
            WriteKey(writer, time, Vector3.Zero);
        }

        return stream.ToArray();
    }

    private static void WriteKey(BinaryWriter writer, ushort time, Vector3 value)
    {
        writer.Write(time);
        writer.Write((ushort)0);
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static byte[] BuildCif(string type)
    {
        return BuildCif(2, new Declaration(Body, type, Rig));
    }

    private static byte[] BuildCif(int version, params Declaration[] declarations)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteHeader(writer, 1, "Version");
        writer.Write(version);
        WriteHeader(writer, 1, "numObjects");
        writer.Write(declarations.Length);
        WriteHeader(writer, 2, "camanimduration");
        writer.Write(3f);
        WriteHeader(writer, 12, "Objects");
        writer.Write((byte)10);
        writer.Write(checked((ushort)declarations.Length));
        foreach (var declaration in declarations)
        {
            WriteHeader(writer, 13, "ObjectName");
            writer.Write(declaration.Name);
            WriteHeader(writer, 13, "Type");
            writer.Write(QbChecksum.HashLower(declaration.Type));
            WriteHeader(writer, 13, "SkeletonName");
            writer.Write(declaration.Skeleton);
            writer.Write((byte)0);
        }

        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static void WriteHeader(BinaryWriter writer, byte type, string name)
    {
        writer.Write(type);
        writer.Write(QbChecksum.HashLower(name));
    }

    private Fixture Open(IReadOnlyList<Member> members, string suffix = ".cut.psp")
    {
        var directory = paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "psp_oba_owner_" + Guid.NewGuid().ToString("N") + suffix);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(members.Count);
        var offset = checked(8 + members.Count * 16);
        foreach (var member in members)
        {
            writer.Write(offset);
            writer.Write(member.Payload.Length);
            writer.Write(member.Key);
            writer.Write(member.Extension);
            offset = checked(offset + member.Payload.Length);
        }

        foreach (var member in members)
        {
            writer.Write(member.Payload);
        }

        File.WriteAllBytes(path, stream.ToArray());
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
        if (backend == null)
        {
            File.Delete(path);
            throw new InvalidDataException("Synthetic CUT could not be opened.");
        }

        return new Fixture(path, backend);
    }

    private Fixture OpenReal(string name)
    {
        var path = paths.FindSampleFile(Build, name);
        Assert.SkipWhen(path == null, "Remix fixture unavailable");
        return OpenRealPath(path);
    }

    private static Fixture OpenRealPath(string path)
    {
        return new Fixture(path,
            ArchiveAssetBackend.TryOpenIncludingCut(path) ?? throw new InvalidDataException("Invalid fixture CUT"),
            false);
    }

    private static void WriteU32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static void WriteFloat(byte[] data, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
    }

    private sealed record ObjectTrack(uint Name, ushort[] Q, ushort[] T);

    private sealed record Declaration(uint Name, string Type, uint Skeleton);

    private sealed record Member(uint Key, uint Extension, byte[] Payload);

    private sealed record Fixture(string Path, ArchiveAssetBackend Backend, bool DeleteFile = true) : IDisposable
    {
        public void Dispose()
        {
            Backend.FileSystem.Dispose();
            if (DeleteFile)
            {
                File.Delete(Path);
            }
        }
    }
}
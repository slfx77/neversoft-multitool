using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

/// <summary>
///     Synthetic ownership/adversarial gates, independent of corpus availability
///     and compression-table lookup. These do not claim visual playback fidelity.
/// </summary>
public sealed class PspCutAnimationOwnershipValidationTests(TestPaths paths)
{
    private static readonly float[] ZeroTime = [0f];
    private static readonly float[] IdentityRotation = [0f, 0f, 0f, 1f];
    private static readonly float[] ZeroTranslation = [0f, 0f, 0f];

    private const uint SkinKey = 0x10203040;
    private const uint RigKey = 0x50607080;
    private const uint CifExtension = 0x508AE2F2;
    private const uint SkinExtension = 0xFD8697E1;
    private const uint RigExtension = 0xEDD8D75F;
    private const uint SkaExtension = 0xEAB51346;
    private const uint CameraExtension = 0x05CA1497;

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ValidCifVersions_UseNumericCameraOrderAndPermitAnEmptyImportSelection(int version)
    {
        var members = Members(BuildCif(version));
        // Physical TOC order is not the camera's numeric index order.
        (members[3], members[4]) = (members[4], members[3]);
        using var fixture = Open(members);
        var map = ReadMap(fixture);
        Assert.Equal([0, 1], map.Segments.Select(segment => segment.Index));
        Assert.Equal([0f, 2f], map.Segments.Select(segment => segment.StartTime));
        Assert.Equal([1f, 3f], map.Segments.Select(segment => segment.EndTime));
        Assert.Equal([SkinKey, SkinKey + 10], map.Clips.Select(clip => clip.Entry.Crc));
        var prepared = PspCutAnimationImport.Prepare(Request(fixture), fixture.Mesh);
        Assert.Single(prepared.Skeleton.Bones);
        Assert.Empty(prepared.Animations);
    }

    [Theory]
    [InlineData("version1")]
    [InlineData("version4")]
    [InlineData("floatVersion")]
    [InlineData("duplicateVersion")]
    [InlineData("count")]
    [InlineData("durationNaN")]
    [InlineData("durationNegative")]
    [InlineData("durationMismatch")]
    [InlineData("zeroObject")]
    [InlineData("missingObject")]
    public void MalformedCifShape_RejectsTheCatalog(string mutation)
    {
        var cif = mutation switch
        {
            "version1" => BuildCif(1),
            "version4" => BuildCif(4),
            "floatVersion" => BuildCif(floatVersion: true),
            "duplicateVersion" => BuildCif(duplicateVersion: true),
            "count" => BuildCif(declaredCount: 2),
            "durationNaN" => BuildCif(duration: float.NaN),
            "durationNegative" => BuildCif(duration: -1),
            "durationMismatch" => BuildCif(duration: 4),
            "zeroObject" => BuildCif(objects: [OwnedObject(), new ObjectDeclaration(0, null)]),
            "missingObject" => BuildCif(objects: [OwnedObject(), new ObjectDeclaration(null, null)]),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };
        using var fixture = Open(Members(cif));
        Assert.False(PspCutAnimationCatalog.TryRead(fixture.Backend, out var map));
        Assert.Null(map);
    }

    [Theory]
    [InlineData("missingZero")]
    [InlineData("gap")]
    [InlineData("duplicate")]
    [InlineData("absent")]
    public void CameraIndices_MustBeOneContiguousUniqueNumericDomain(string mutation)
    {
        var members = Members();
        switch (mutation)
        {
            case "missingZero": members.RemoveAt(3); break;
            case "gap": members[4] = members[4] with { Key = 2 }; break;
            case "duplicate": members[4] = members[4] with { Key = 0 }; break;
            case "absent": members.RemoveAll(member => member.Extension == CameraExtension); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        using var fixture = Open(members);
        Assert.False(PspCutAnimationCatalog.TryRead(fixture.Backend, out _));
    }

    [Theory]
    [InlineData("overlap")]
    [InlineData("reverseTimes")]
    [InlineData("duplicateTimes")]
    [InlineData("emptyQ")]
    [InlineData("emptyT")]
    [InlineData("headerEnd")]
    [InlineData("durationNaN")]
    [InlineData("twoBones")]
    [InlineData("notCamera")]
    [InlineData("declaredCount")]
    [InlineData("nonfiniteQ")]
    [InlineData("nonfiniteT")]
    [InlineData("keyPadding")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public void CameraPayload_MustHaveExactShapeAndMonotonicNonoverlappingWindows(string mutation)
    {
        var members = Members();
        var camera = BuildCamera([0, 60], [0, 60], 1);
        switch (mutation)
        {
            case "overlap":
                members[4] = new Member(1, CameraExtension, BuildCamera([60, 180], [60, 180], 3));
                break;
            case "reverseTimes": camera = BuildCamera([60, 0], [0, 60], 1); break;
            case "duplicateTimes": camera = BuildCamera([0, 0], [0, 60], 1); break;
            case "emptyQ": camera = BuildCamera([], [0, 60], 1); break;
            case "emptyT": camera = BuildCamera([0, 60], [], 1); break;
            case "headerEnd": WriteFloat(camera, 8, 2); break;
            case "durationNaN": WriteFloat(camera, 8, float.NaN); break;
            case "twoBones": camera = BuildCamera([0, 60], [0, 60], 1, 2); break;
            case "notCamera": WriteU32(camera, 4, SkaFile.FlagPlatform | SkaFile.FlagHiResFramePointers); break;
            case "declaredCount": WriteU32(camera, 16, 3); break;
            case "nonfiniteQ": WriteFloat(camera, 36, float.NaN); break;
            case "nonfiniteT": WriteFloat(camera, 68, float.PositiveInfinity); break;
            case "keyPadding": camera[34] = 1; break;
            case "truncated": camera = camera[..^1]; break;
            case "trailing": camera = [.. camera, 0]; break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        members[3] = new Member(0, CameraExtension, camera);
        using var fixture = Open(members);
        Assert.False(PspCutAnimationCatalog.TryRead(fixture.Backend, out _));
    }

    [Fact]
    public void DuplicateUnsupportedObjectNames_InvalidateEvenAnOtherwiseUnambiguousSkin()
    {
        var cif = BuildCif(objects:
            [OwnedObject(), new ObjectDeclaration(0x88776655, null), new ObjectDeclaration(0x88776655, null)]);
        using var fixture = Open(Members(cif));
        Assert.True(PspCutSkinRigResolver.TryRead(fixture.Backend, out var rigs));
        Assert.Single(rigs!.Bindings); // rejection must not rely on an empty rig map
        Assert.False(PspCutAnimationCatalog.TryRead(fixture.Backend, out _));
    }

    [Fact]
    public void CompetingObjectPlusTenClaim_DoesNotDonateAnUnsupportedObjectsClip()
    {
        var cif = BuildCif(objects: [OwnedObject(), new ObjectDeclaration(SkinKey + 10, null)]);
        using var fixture = Open(Members(cif));
        var map = ReadMap(fixture);
        var clip = Assert.Single(map.Clips);
        Assert.Equal(SkinKey, clip.Entry.Crc);
        Assert.Equal(0, clip.Segment.Index);
        Assert.DoesNotContain(map.Clips, candidate => candidate.Entry.Crc == SkinKey + 10);
    }

    [Fact]
    public void DuplicatePhysicalSka_OmitsOnlyTheAmbiguousSlotAndPreservesLaterOwnership()
    {
        var members = Members();
        members.Add(members.Single(member => member is { Extension: SkaExtension, Key: SkinKey }));
        using var fixture = Open(members);
        var clip = Assert.Single(ReadMap(fixture).Clips);
        Assert.Equal(1, clip.Segment.Index);
        Assert.Equal(SkinKey + 10, clip.Entry.Crc);
    }

    [Fact]
    public void MissingFirstSka_StillFindsTheLaterSlotWithoutUsingAnotherSameCountClip()
    {
        var members = Members();
        members.RemoveAll(member => member is { Extension: SkaExtension, Key: SkinKey });
        members.Add(new Member(0xFFEEDDCC, SkaExtension, BuildCamera([0, 60], [0, 60], 1)));
        using var fixture = Open(members);
        var clip = Assert.Single(ReadMap(fixture).Clips);
        Assert.Equal(1, clip.Segment.Index);
        Assert.Equal(SkinKey + 10, clip.Entry.Crc);
    }

    [Fact]
    public void Decode_RejectsAnEqualValuedClipRecordThatWasNotIssuedByItsCatalog()
    {
        using var fixture = Open(Members());
        var map = ReadMap(fixture);
        var issued = map.Clips[0];
        var forged = issued with { };
        Assert.Equal(issued, forged);
        Assert.NotSame(issued, forged);
        var error = Assert.Throws<InvalidDataException>(() => PspCutAnimationCatalog.Decode(map, forged, 1));
        Assert.Contains("does not belong", error.Message);
    }

    [Fact]
    public void Import_RejectsForgedAndCrossHandleEntriesDespiteIdenticalMetadataAndBoneCounts()
    {
        using var fixture = Open(Members());
        using var other = Open(Members());
        var entry = fixture.Source.Entry;
        var forged = new ArchiveEntry
        {
            Name = entry.Name,
            Directory = entry.Directory,
            Crc = entry.Crc,
            Offset = entry.Offset,
            Size = entry.Size
        };
        Assert.Equal(entry.Offset, other.Source.Entry.Offset);
        Assert.Equal(entry.Size, other.Source.Entry.Size);
        Assert.Single(PspCutAnimationImport.Prepare(Request(fixture), fixture.Mesh).Skeleton.Bones);
        foreach (var foreign in new[] { forged, other.Source.Entry })
        {
            var source = new ArchiveAssetSource(fixture.Backend, foreign);
            Assert.False(PspCutAnimationCatalog.MatchesSkin(source, ReadMap(fixture).Clips[0].Owner));
            Assert.Throws<InvalidDataException>(() => PspCutAnimationImport.Prepare(
                Request(fixture, source), fixture.Mesh));
        }
    }

    [Theory]
    [InlineData("jointRange")]
    [InlineData("zeroWeight")]
    [InlineData("truncatedRig")]
    [InlineData("wrongRigVersion")]
    [InlineData("nonfiniteRig")]
    public void Import_RejectsIncompatibleGeometryAndSkeletonShapes(string mutation)
    {
        var members = Members();
        var rig = BuildSkeleton();
        switch (mutation)
        {
            case "jointRange": members[1] = new Member(SkinKey, SkinExtension, BuildSkin(1)); break;
            case "zeroWeight": members[1] = new Member(SkinKey, SkinExtension, BuildSkin(weight: 0)); break;
            case "truncatedRig": rig = rig[..^1]; break;
            case "wrongRigVersion": WriteU32(rig, 0, 99); break;
            case "nonfiniteRig": WriteFloat(rig, 40, float.NaN); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        members[2] = new Member(RigKey, RigExtension, rig);
        using var fixture = Open(members);
        _ = ReadMap(fixture); // an ownership declaration alone is insufficient
        Assert.Throws<InvalidDataException>(() => PspCutAnimationImport.Prepare(Request(fixture), fixture.Mesh));
    }

    [Fact]
    public void Import_RejectsAnEqualCountForeignRigAndOutOfDomainSelections()
    {
        using var fixture = Open(Members());
        var map = ReadMap(fixture);
        var changedRig = SkeletonFile.Parse(BuildSkeleton(0x11223344));
        var rigName = Assert.Single(map.SkinRigs.Bindings).SkeletonEntryName;
        Assert.Single(changedRig.Bones);
        Assert.Throws<InvalidDataException>(() => PspCutAnimationImport.Prepare(
            Request(fixture, rig: changedRig, rigName: rigName), fixture.Mesh));
        foreach (var indices in new[] { new[] { -1 }, new[] { 2 }, new[] { 0, int.MaxValue } })
        {
            Assert.Throws<InvalidDataException>(() => PspCutAnimationImport.Prepare(
                Request(fixture, indices: indices), fixture.Mesh));
        }
    }

    [Theory]
    [InlineData(float.NaN, 1f)]
    [InlineData(0f, float.PositiveInfinity)]
    [InlineData(-1f, 1f)]
    [InlineData(2f, 1f)]
    public void Rebase_RejectsNonfiniteNegativeAndReversedWindows(float start, float end)
    {
        Assert.Throws<InvalidDataException>(() => PspCutAnimationCatalog.Rebase(
            Animation([], [new SkaTranslationKey(0, Vector3.Zero)]),
            new PspCutAnimationCatalog.Segment(0, start, end)));
    }

    [Fact]
    public void Rebase_RejectsEmptyTranslationAndNonfiniteTranslationEvenOutsideTheWindow()
    {
        Assert.Throws<InvalidDataException>(() =>
            PspCutAnimationCatalog.Rebase(Animation([], []), new PspCutAnimationCatalog.Segment(0, 2, 3)));
        Assert.Throws<InvalidDataException>(() => PspCutAnimationCatalog.Rebase(
            Animation([],
                [new SkaTranslationKey(0, new Vector3(float.NaN, 0, 0)), new SkaTranslationKey(2, Vector3.Zero)]),
            new PspCutAnimationCatalog.Segment(0, 2, 3)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiteralIdentityAndZero_OverrideANonneutralBindEvenForOneKeyWindows(bool emptyRotation)
    {
        var bind = Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(7, 8, 9);
        var document = new ModelDocument { Name = "literal_constants" };
        var skeleton = new ModelSkeleton { Name = "nonneutral" };
        skeleton.Bones.Add(new ModelBone { Name = "root", LocalTransform = bind });
        document.Skeletons.Add(skeleton);
        var animation = PspCutAnimationCatalog.Rebase(Animation(
            emptyRotation ? [] : [new SkaRotationKey(5, Quaternion.Identity)],
            [new SkaTranslationKey(5, Vector3.Zero)]), new PspCutAnimationCatalog.Segment(0, 5, 5));
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [("literal", animation)],
            preserveConstantChannels: true);
        var channels = Assert.Single(document.Animations).Channels;
        Assert.Equal(2, channels.Count);
        var q = Assert.Single(channels, channel => channel.Property == ModelAnimationProperty.Rotation);
        var t = Assert.Single(channels, channel => channel.Property == ModelAnimationProperty.Translation);
        Assert.Equal(ZeroTime, q.Times);
        Assert.Equal(IdentityRotation, q.Values);
        Assert.Equal(ZeroTime, t.Times);
        Assert.Equal(ZeroTranslation, t.Values);
        Assert.Equal(bind, skeleton.Bones[0].LocalTransform);
    }

    private static SkaAnimation Animation(SkaRotationKey[] q, SkaTranslationKey[] t)
    {
        return new SkaAnimation
        {
            Version = 1,
            Flags = 0x06919000,
            Duration = 10,
            BoneTracks = [new SkaBoneTrack { BoneIndex = 0, RotationKeys = q, TranslationKeys = t }]
        };
    }

    private static MeshImportRequest Request(Fixture fixture, AssetSource? source = null,
        IReadOnlyList<int>? indices = null, Ps2Skeleton? rig = null, string? rigName = null)
    {
        return new MeshImportRequest
        {
            Source = source ?? fixture.Source,
            FileName = fixture.Source.EntryName,
            OutputStem = "synthetic_owner",
            SourceKind = ModelSourceKind.XbxScene,
            PspCutAnimationIndices = indices ?? [],
            PreparedSkeleton = rig,
            PreparedSkeletonSourceName = rigName,
            CancellationToken = TestContext.Current.CancellationToken
        };
    }

    private static PspCutAnimationCatalog.Map ReadMap(Fixture fixture)
    {
        Assert.True(PspCutAnimationCatalog.TryRead(fixture.Backend, out var map));
        Assert.NotNull(map);
        return map;
    }

    private static List<Member> Members(byte[]? cif = null)
    {
        return
        [
            new Member(0, CifExtension, cif ?? BuildCif()),
            new Member(SkinKey, SkinExtension, BuildSkin()),
            new Member(RigKey, RigExtension, BuildSkeleton()),
            new Member(0, CameraExtension, BuildCamera([0, 60], [0, 60], 1)),
            new Member(1, CameraExtension, BuildCamera([120, 180], [120, 180], 3)),
            // Catalog enumeration establishes ownership without decoding SKAs; the
            // physical members deliberately have the same count as other candidates.
            new Member(SkinKey, SkaExtension, BuildCamera([0, 60], [0, 60], 1)),
            new Member(SkinKey + 10, SkaExtension, BuildCamera([120, 180], [120, 180], 3))
        ];
    }

    private static ObjectDeclaration OwnedObject()
    {
        return new ObjectDeclaration(SkinKey, RigKey);
    }

    private static byte[] BuildCif(int version = 2, float duration = 3,
        ObjectDeclaration[]? objects = null, int? declaredCount = null,
        bool floatVersion = false, bool duplicateVersion = false)
    {
        objects ??= [OwnedObject()];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteFieldHeader(writer, floatVersion ? (byte)2 : (byte)1, "Version");
        if (floatVersion)
        {
            writer.Write((float)version);
        }
        else
        {
            writer.Write(version);
        }

        if (duplicateVersion)
        {
            WriteFieldHeader(writer, 1, "Version");
            writer.Write(version);
        }

        WriteFieldHeader(writer, 1, "numObjects");
        writer.Write(declaredCount ?? objects.Length);
        WriteFieldHeader(writer, 2, "camanimduration");
        writer.Write(duration);
        WriteFieldHeader(writer, 12, "Objects");
        writer.Write((byte)10);
        writer.Write(checked((ushort)objects.Length));
        foreach (var declaration in objects)
        {
            if (declaration.Key is { } key)
            {
                WriteName(writer, "ObjectName", key);
            }

            WriteName(writer, "Type", QbChecksum.HashLower(declaration.Rig.HasValue
                ? "InternalSkinnedModel"
                : "ExternalSkinnedModel"));
            if (declaration.Rig is { } rig)
            {
                WriteName(writer, "SkeletonName", rig);
            }

            writer.Write((byte)0);
        }

        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static void WriteFieldHeader(BinaryWriter writer, byte type, string name)
    {
        writer.Write(type);
        writer.Write(QbChecksum.HashLower(name));
    }

    private static void WriteName(BinaryWriter writer, string name, uint value)
    {
        WriteFieldHeader(writer, 13, name);
        writer.Write(value);
    }

    private static byte[] BuildCamera(ushort[] qTimes, ushort[] tTimes, float duration, int bones = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(SkaFile.FlagPlatform | SkaFile.FlagCameraData | SkaFile.FlagHiResFramePointers);
        writer.Write(duration);
        writer.Write(bones);
        writer.Write(qTimes.Length * bones);
        writer.Write(tTimes.Length * bones);
        writer.Write(0u);
        for (var bone = 0; bone < bones; bone++)
        {
            writer.Write(checked((short)qTimes.Length));
            writer.Write(checked((short)tTimes.Length));
        }

        foreach (var times in new[] { qTimes, tTimes })
        {
            for (var bone = 0; bone < bones; bone++)
            {
                foreach (var time in times)
                {
                    writer.Write(time);
                    writer.Write((ushort)0);
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Write(0f);
                }
            }
        }

        return stream.ToArray();
    }

    private static byte[] BuildSkeleton(uint boneName = 1)
    {
        var data = new byte[56];
        WriteU32(data, 0, 2);
        WriteU32(data, 8, 1);
        WriteU32(data, 12, boneName);
        WriteFloat(data, 36, 1);
        WriteFloat(data, 52, 1);
        return data;
    }

    private static byte[] BuildSkin(int joint = 0, byte weight = 248)
    {
        // One weighted GE triangle, one palette CALL, 18 bytes per vertex.
        var data = new byte[0x78 + 56];
        WriteU32(data, 0, PspGeMeshFile.Magic);
        WriteU32(data, 8, 0x60);
        WriteU32(data, 0x14, 0x60);
        WriteU32(data, 0x20, 0x78);
        WriteU32(data, 0x24, 56);
        WriteU32(data, 0x2C, 0x60);
        WriteU32(data, 0x30, 24);
        WriteU32(data, 0x60, 0x2A000000);
        WriteU32(data, 0x64, 0x0A000000 | checked((uint)joint * 0x40));
        WriteU32(data, 0x68, 0x1200033A);
        WriteU32(data, 0x6C, 0x04030003);
        WriteU32(data, 0x70, 0xFF000000);
        WriteU32(data, 0x74, 0x0B000000);
        for (var vertex = 0; vertex < 3; vertex++)
        {
            var offset = 0x78 + vertex * 18;
            data[offset] = weight;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 6), 0xFFFF);
            data[offset + 10] = 127;
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 12), vertex == 1 ? (short)16 : (short)0);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 16), vertex == 2 ? (short)16 : (short)0);
        }

        return data;
    }

    private Fixture Open(IReadOnlyList<Member> members)
    {
        var directory = paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "psp_animation_ownership_" + Guid.NewGuid().ToString("N") + ".cut.psp");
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
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
            Assert.NotNull(backend);
            var entry = Assert.Single(backend.Entries, entry => entry.Crc == SkinKey
                                                                && entry.Name.EndsWith(".skin.psp",
                                                                    StringComparison.OrdinalIgnoreCase));
            return new Fixture(path, backend, new ArchiveAssetSource(backend, entry));
        }
        catch
        {
            backend?.FileSystem.Dispose();
            File.Delete(path);
            throw;
        }
    }

    private static void WriteU32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static void WriteFloat(byte[] data, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
    }

    private sealed record ObjectDeclaration(uint? Key, uint? Rig);

    private sealed record Member(uint Key, uint Extension, byte[] Payload);

    private sealed record Fixture(string Path, ArchiveAssetBackend Backend, ArchiveAssetSource Source) : IDisposable
    {
        public PspGeMeshFile Mesh => PspGeMeshFile.Parse(Source.ReadBytes());

        public void Dispose()
        {
            Backend.FileSystem.Dispose();
            File.Delete(Path);
        }
    }
}
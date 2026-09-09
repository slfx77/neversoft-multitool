using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

/// <summary>Runtime timing evidence and the bounded CUT previously lost to OBA/CAM duration equality.</summary>
public sealed class PspCutObjectMotionBoundaryTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const int TextFileOffset = 0x80;
    private const uint FaceBody = 0x5E9F5D28;

    [Fact]
    public void ShippedRuntime_CameraBoundaryAdvancesBothStreamsWithoutComparingObaDuration()
    {
        var data = ReadBoot();
        Assert.Equal("EFB479D09C4FFEF21353A0B0156251DF3F2B0A02440A2FEB05EFB112F759DFB2",
            Hash(data.AsSpan(TextFileOffset + 0x90DFC, 0x188)));
        AssertInstructions(data,
            // 1/30 and .001 are added to CAM duration (data pointer +1C).
            (0x90DFC, 0x3C043D08u), (0x90E00, 0x34848889u),
            (0x90E14, 0x8E04001Cu), (0x90E18, 0x3C053A83u),
            (0x90E1C, 0xC48C0000u), (0x90E20, 0x34A5126Fu),
            (0x90E24, 0x460D6380u), (0x90E2C, 0x460F7380u),
            (0x90E30, 0xC60C348Cu), (0x90E34, 0x460E603Cu),
            (0x90E3C, 0x45030093u), // before boundary: bypass BOTH replacements
                                    // Same branch first increments CAM counter, then OBA counter.
            (0x90E48, 0x8E113474u), (0x90E6C, 0xAE063474u),
            (0x90EE4, 0xAE02001Cu), // install CAM data
            (0x90EF0, 0x8E113478u), (0x90EF4, 0x8E040010u),
            (0x90F04, 0x26260001u), (0x90F0C, 0xAE063478u),
            (0x90F08, 0x3C050025u), (0x90F14, 0x0C023D35u),
            (0x90F18, 0x24A5E40Cu), // generate name with literal _OBA and index
            (0x90F68, 0xAE120014u), (0x90F70, 0x0C015729u),
            (0x90F78, 0xAE020020u)); // install OBA data, no duration comparison
        Assert.Equal("5F4F424100", Convert.ToHexString(data.AsSpan(0x24E48C, 5)));

        // This proves the stream-switch condition, not a full cutscene clock
        // emulator. Isolated portable clips retain the authored CAM key window;
        // the runtime's extra transition delay is not appended to each export.
    }

    [Fact]
    public void ShippedRuntime_ObaSamplesSharedTimeAndBracketsOrHoldsActualKeys()
    {
        var data = ReadBoot();
        Assert.Equal("CB806BADD6124FE456B3BE7556697E916DD162CEB603225C284BF230BF40C9BF",
            Hash(data.AsSpan(TextFileOffset + 0x90824, 0x30)));
        Assert.Equal("8C182B3E93F27EBE2160B4BA2CA5666743CC0C1730338CBF348E950568EAA603",
            Hash(data.AsSpan(TextFileOffset + 0x15F88, 0x36C)));
        // Retained corroboration: cutscenedetails.cpp:4781-4787 passes
        // m_currentTime straight to QuickAnim. Its old duration-based
        // PlaySequence is commented out at 3139. NxQuickAnim.cpp:388-394 forwards
        // time to BonedAnim.cpp:1665-1887 GetInterpolatedCameraFrames, which
        // multiplies by 60, brackets real timestamps, and holds the last frame.
        // The separate IsValidTime duration predicate is not called here.
        AssertInstructions(data,
            (0x90824, 0x8EC40020u), // OBA animation data
            (0x9082C, 0xC6CC348Cu), (0x90830, 0xC6CD3494u),
            (0x9083C, 0x460D6301u), // shared currentTime minus CAM correction
            (0x90848, 0x0C0057E2u),
            (0x15FDC, 0x3C044270u), (0x15FF4, 0x461A6682u), // time * 60
                                                            // Q's last key has both endpoints equal and alpha zero.
            (0x1605C, 0x54850005u), (0x16064, 0x02E6A021u),
            (0x16068, 0x4600A586u), (0x16070, 0xAFB40020u),
            // Otherwise Q alpha is (time - previous timestamp) / (next - previous).
            (0x16098, 0x460CD03Cu), (0x160D0, 0x460CD03Eu),
            (0x16134, 0x460CD581u), (0x16140, 0x460C6B01u),
            (0x16144, 0x460CB583u),
            // T has the identical last-key hold and timestamp interpolation.
            (0x1619C, 0x54850005u), (0x161A4, 0x02C69821u),
            (0x161A8, 0x4600A606u), (0x161B0, 0x0260F025u),
            (0x161C4, 0x460CD03Cu), (0x161E8, 0x460CD03Eu),
            (0x16228, 0x460CD601u), (0x1622C, 0x460C6B01u),
            (0x16230, 0x460CC603u));
    }

    [Theory]
    [InlineData(FaceBody, 50, false)]
    [InlineData(FaceBody + 1, 25, true)]
    public void FaceCut_LongerObaHeaderRetainsExactBodyAndParentedHeadClips(uint objectKey, int bones, bool isHead)
    {
        var path = FixturePath("USRDIR", "datap", "cutscenes", "test_character_face.cut.psp");
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        Assert.True(PspCutObjectMotionCatalog.TryRead(backend, out var motion));
        Assert.NotNull(motion);
        var window = Assert.Single(motion.AnimationCatalog.Segments);
        Assert.Equal(new PspCutAnimationCatalog.Segment(0, 0, 10), window);
        Assert.Equal(2, motion.AnimationCatalog.Clips.Count);
        Assert.Equal(2, motion.Owners.Count);
        Assert.Equal(isHead, motion.Owners[objectKey].IsHead);
        Assert.Equal(isHead ? FaceBody : null, motion.Owners[objectKey].ParentBodyObjectKey);

        var obaEntry = Assert.Single(backend.Entries, entry => entry.Crc == 0 && entry.Name.EndsWith(".oba", StringComparison.Ordinal));
        var obaBytes = backend.ReadEntryBytes(obaEntry);
        Assert.Equal(956L, obaEntry.Offset);
        Assert.Equal(100, obaBytes.Length);
        Assert.Equal("CB76E6879754EB3079BF22470C51FFF44C8244A5DEB991EC126AB2D0ED75D643", Hash(obaBytes));
        Assert.Equal(602 / 60f, BinaryPrimitives.ReadSingleLittleEndian(obaBytes.AsSpan(8)));
        // The header extends by two ticks, but all four real keys end at CAM's
        // tick 600. This is a hold, not an excuse to rescale a ten-second clip.
        Assert.True(PspCutObjectMotionCatalog.TryReadSegment(motion, 0, out var segment));
        var world = Assert.Single(segment!.Tracks).Value;
        Assert.Equal(FaceBody, world.BoneNameChecksum);
        Assert.Equal([0f, 10f], world.RotationKeys.Select(key => key.Time));
        Assert.Equal([0f, 10f], world.TranslationKeys.Select(key => key.Time));
        var clip = Assert.Single(motion.AnimationCatalog.Clips, candidate =>
            candidate.Owner.SkinNameChecksum == objectKey);
        Assert.True(PspCutAnimationImport.TryGetPlacement(motion, clip, out var placement, out var parent));
        Assert.Same(world, placement);
        Assert.Equal(isHead ? FaceBody : null, parent?.Owner.SkinNameChecksum);

        var skinEntry = Assert.Single(backend.Entries, entry => entry.Crc == objectKey
                                                                && entry.Offset == clip.Owner.SkinOffset &&
                                                                entry.Size == clip.Owner.SkinSize);
        var source = new ArchiveAssetSource(backend, skinEntry);
        var request = new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "face",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeAllPspCutAnimations = true,
            CancellationToken = TestContext.Current.CancellationToken
        };
        // No caller-supplied rig or clip: exercise the final authenticated import
        // boundary, including the head's exact same-segment parent SKA and SKE.
        var document = new MeshModelParser().Parse(request);
        Assert.Equal(bones, Assert.Single(document.Skeletons).Bones.Count);
        Assert.True(document.Meshes.SelectMany(mesh => mesh.Primitives).Sum(primitive => primitive.TriangleCount) > 0);
        var animation = Assert.Single(document.Animations);
        Assert.Equal("face_segment_00", animation.Name);
        Assert.Equal(bones * 3, animation.Channels.Count);
        foreach (var channel in animation.Channels)
        {
            Assert.Equal(0f, channel.Times[0]);
            Assert.Equal(10f, channel.Times[^1]);
            Assert.All(channel.Times, time => Assert.InRange(time, 0, 10));
            Assert.All(channel.Values, value => Assert.True(float.IsFinite(value)));
            if (channel.Property == ModelAnimationProperty.Scale)
            {
                Assert.All(channel.Values, value => Assert.Equal(1f, value));
            }
        }

        var rootT = Assert.Single(animation.Channels, channel => channel is { BoneIndex: 0, Property: ModelAnimationProperty.Translation });
        Assert.True(new Vector3(rootT.Values[0], rootT.Values[1], rootT.Values[2]).Length() > 400);
    }

    private byte[] ReadBoot()
    {
        var data = File.ReadAllBytes(FixturePath("SYSDIR", "BOOT.BIN"));
        Assert.Equal("4E364336019F3B561468935B0B5A2E58E30C5EABF6D912A680B67D730AB8FCB1", Hash(data));
        Assert.Equal(0x464C457Fu, BinaryPrimitives.ReadUInt32LittleEndian(data));
        return data;
    }

    private string FixturePath(params string[] relative)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine([paths.SampleBuildsDir!, Build, "PSP_GAME", .. relative]);
        Assert.SkipWhen(!File.Exists(path), "Physical Remix fixture unavailable");
        return path;
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static void AssertInstructions(byte[] data, params (int Address, uint Word)[] instructions)
    {
        foreach (var (address, word) in instructions)
        {
            Assert.Equal(word, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(TextFileOffset + address)));
        }
    }
}
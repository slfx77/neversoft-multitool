using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>
///     Source-clock provenance only: this does not claim that portable seconds
///     interpolation reproduces the native endpoint branches. Remix multiplies
///     float input seconds by 60 and compares against original integer ticks.
/// </summary>
public sealed class SkaRemixSourceTickTests(TestPaths paths, ITestOutputHelper output)
{
    private static readonly int[] ExpectedCompactTicks = [0, 63, 127];
    private static readonly bool[] ExpectedMixedSigns = [true, false, true];
    private static readonly bool[] ExpectedNegativeSigns = [true, true, true];
    private static readonly int[] ExpectedRotationTicks = [63, 17000, 32767];
    private static readonly int[] ExpectedTranslationTicks = [63, 32768, 65535];

    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Theory]
    [InlineData(0x06919000u)]
    [InlineData(0x06919100u)]
    public void ExactRemixProfiles_RetainSourceTicksWithoutChangingPortableKeys(uint flags)
    {
        int[] ticks = [0, 63, 127];
        var track = Assert.Single(SkaFile.Parse(BuildClip(flags, ticks, ticks)).BoneTracks);
        Assert.Equal(ticks, track.SourceRotationTicks);
        Assert.Equal(ticks, track.SourceTranslationTicks);
        Assert.Equal(ExpectedNegativeSigns, track.SourceRotationWNegative);
        Assert.Equal(Enumerable.Repeat(new Vector3(-62f / 64f, 3f / 64f, 2f / 64f), 3),
            track.SourceRotationComponents);
        Assert.Equal(ticks.Select(tick => tick / 60f), track.RotationKeys.Select(key => key.Time));
        Assert.Equal(ticks.Select(tick => tick / 60f), track.TranslationKeys.Select(key => key.Time));
        Assert.All(track.RotationKeys, key =>
        {
            // Compact signed XYZ (-62,3,2)/64, conjugated in the existing IR.
            Assert.Equal(62f / 64f, key.Rotation.X);
            Assert.Equal(-3f / 64f, key.Rotation.Y);
            Assert.Equal(-2f / 64f, key.Rotation.Z);
        });
        Assert.All(track.TranslationKeys,
            key => Assert.Equal(new Vector3(-1, 2, 3), key.Translation));
        // This is the motivating counterexample: decoded seconds do not round
        // trip exactly through the runtime's float multiply, despite the raw
        // source tick being exactly representable as a float.
        Assert.Equal(63, track.SourceRotationTicks![1]);
        Assert.NotEqual(63f, track.RotationKeys[1].Time * 60f);
    }

    [Fact]
    public void SeparateQAndFullTTimestamps_RetainTheActualEncodedIntegers()
    {
        // Retention does not silently reinterpret sign bits or tighten the
        // shared parser. The native consumer separately admits its supported
        // nonnegative signed-Q15/T16 domains.
        var track = Assert.Single(SkaFile.Parse(BuildClip(
            0x06919100, [63, 17000, 32767], [63, 32768, 65535])).BoneTracks);
        Assert.Equal(ExpectedRotationTicks, track.SourceRotationTicks);
        Assert.Equal(ExpectedTranslationTicks, track.SourceTranslationTicks);
    }

    [Theory]
    [InlineData(0x06919000u)]
    [InlineData(0x06919100u)]
    public void CompressedZeroQuaternion_RetainsItsPacketSignDespitePortableIdentity(uint flags)
    {
        var bytes = BuildClip(flags, [63], []);
        bytes.AsSpan((flags & 0x100) != 0 ? 44 : 42, 3).Clear();
        var track = Assert.Single(SkaFile.Parse(bytes).BoneTracks);
        Assert.Equal(Quaternion.Identity, Assert.Single(track.RotationKeys).Rotation);
        Assert.True(Assert.Single(track.SourceRotationWNegative!));
        Assert.Equal(Vector3.Zero, Assert.Single(track.SourceRotationComponents!));
        Assert.Equal(63, Assert.Single(track.SourceRotationTicks!));
    }

    [Theory]
    [InlineData(0x06919000u, false, false)]
    [InlineData(0x06919100u, false, false)]
    [InlineData(0x06919000u, true, false)]
    [InlineData(0x06919100u, false, true)]
    public void AuthoredEmptyChannels_HaveEmptySourceArraysRatherThanMissingProvenance(
        uint flags, bool qPresent, bool tPresent)
    {
        var track = Assert.Single(SkaFile.Parse(BuildClip(flags,
            qPresent ? [63] : [], tPresent ? [63] : [])).BoneTracks);
        Assert.NotNull(track.SourceRotationTicks);
        Assert.NotNull(track.SourceTranslationTicks);
        Assert.NotNull(track.SourceRotationWNegative);
        Assert.NotNull(track.SourceRotationComponents);
        Assert.Equal(track.RotationKeys.Length, track.SourceRotationTicks.Length);
        Assert.Equal(track.TranslationKeys.Length, track.SourceTranslationTicks.Length);
        Assert.Equal(track.RotationKeys.Length, track.SourceRotationWNegative.Length);
        Assert.Equal(track.RotationKeys.Length, track.SourceRotationComponents.Length);
        if (!qPresent)
        {
            Assert.Empty(track.SourceRotationTicks);
        }

        if (!tPresent)
        {
            Assert.Empty(track.SourceTranslationTicks);
        }
    }

    [Theory]
    [InlineData(0x06800000u)] // Classic THUG compressed grammar.
    [InlineData(0x06810000u)] // THUG2 scalar loose grammar.
    [InlineData(0x06911000u)] // Noncompact THUG2 CUT grammar.
    [InlineData(0x06911100u)] // Noncompact, separate Q timestamps.
    public void OtherCompressedProfiles_DoNotAcquireRemixClockProvenance(uint flags)
    {
        var track = Assert.Single(SkaFile.Parse(BuildClip(flags, [63], [63])).BoneTracks);
        Assert.Single(track.RotationKeys);
        Assert.Single(track.TranslationKeys);
        Assert.Null(track.SourceRotationTicks);
        Assert.Null(track.SourceTranslationTicks);
        Assert.Null(track.SourceRotationWNegative);
        Assert.Null(track.SourceRotationComponents);
    }

    [Theory]
    [InlineData(0x17111000u)]
    [InlineData(0x17111100u)]
    [InlineData(0x17511000u)]
    [InlineData(0x17511100u)]
    public void ExactObjectProfiles_RetainZeroSignAndTinyOriginalXYZWithoutChangingPortableQuaternions(uint flags)
    {
        var track = Assert.Single(SkaFile.ParseLegacyExact(BuildObjectClip(flags)).BoneTracks);
        Assert.Equal(ExpectedCompactTicks, track.SourceRotationTicks);
        Assert.Equal(ExpectedCompactTicks, track.SourceTranslationTicks);
        Assert.Equal(ExpectedMixedSigns, track.SourceRotationWNegative);
        Assert.Equal(new[] { Vector3.Zero, new Vector3(1e-6f, -2e-6f, 3e-6f), Vector3.UnitX },
            track.SourceRotationComponents);
        // Both cases are intentionally still canonicalized by the existing
        // portable parser. Native evaluation must use the retained source.
        Assert.Equal(Quaternion.Identity, track.RotationKeys[0].Rotation);
        Assert.Equal(Quaternion.Identity, track.RotationKeys[1].Rotation);
        Assert.Equal(-1f, track.RotationKeys[2].Rotation.X);
        Assert.Equal(63 / 60f, track.RotationKeys[1].Time);
        Assert.NotEqual(63f, track.RotationKeys[1].Time * 60f);
    }

    [Theory]
    [InlineData(0x17111000u)]
    [InlineData(0x17111100u)]
    [InlineData(0x17511000u)]
    [InlineData(0x17511100u)]
    public void EmptyObjectTracks_RetainEmptyMetadataButDoNotPromiseRuntimeEmptyChannelSemantics(uint flags)
    {
        var track = Assert.Single(SkaFile.ParseLegacyExact(BuildObjectClip(flags, true)).BoneTracks);
        Assert.Empty(Assert.IsType<int[]>(track.SourceRotationTicks));
        Assert.Empty(Assert.IsType<int[]>(track.SourceTranslationTicks));
        Assert.Empty(Assert.IsType<bool[]>(track.SourceRotationWNegative));
        Assert.Empty(Assert.IsType<Vector3[]>(track.SourceRotationComponents));
    }

    [Fact]
    public void OtherObjectProfileOrVersion_HasNoRemixSourceMetadata()
    {
        var otherFlags = BuildObjectClip(0x17110000);
        var otherVersion = BuildObjectClip(0x17111000);
        BinaryPrimitives.WriteUInt32LittleEndian(otherVersion, 2);
        foreach (var bytes in new[] { otherFlags, otherVersion })
        {
            var track = Assert.Single(SkaFile.ParseLegacyExact(bytes).BoneTracks);
            Assert.Null(track.SourceRotationTicks);
            Assert.Null(track.SourceTranslationTicks);
            Assert.Null(track.SourceRotationWNegative);
            Assert.Null(track.SourceRotationComponents);
        }
    }

    [Fact]
    public void EveryU16Timestamp_CanBeIdentifiedButMustNotBeUsedAsARoundTrippedFloatTick()
    {
        var changed = 0;
        for (var tick = 0; tick <= ushort.MaxValue; tick++)
        {
            var seconds = tick / 60f;
            Assert.Equal(tick, (int)Math.Round((double)seconds * 60));
            Assert.Equal(tick, (int)MathF.Round(seconds * 60f));
            if (!(seconds * 60f).Equals(tick))
            {
                changed++;
            }
        }

        Assert.True(changed > 0);
    }

    [CorpusFact]
    public void AllOwnedRemixClips_RetainEveryOriginalQTCountAndCanonicalTimestamp()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, Build,
            "PSP_GAME", "USRDIR", "datap", "cutscenes");
        Assert.SkipWhen(!Directory.Exists(directory), "Remix CUT fixtures unavailable");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);
        long clips = 0, tracks = 0, qTicks = 0, tTicks = 0, emptyQTracks = 0;
        foreach (var file in files)
        {
            var backend = ArchiveAssetBackend.TryOpenIncludingCut(file)
                          ?? throw new InvalidDataException("Invalid fixture CUT");
            using var fileSystem = backend.FileSystem;
            Assert.True(PspCutSkinRigResolver.TryRead(backend, out var rigs));
            if (rigs!.Bindings.Count == 0)
            {
                continue;
            }

            Assert.True(PspCutAnimationCatalog.TryRead(backend, out var map));
            Assert.NotNull(map);
            foreach (var clip in map.Clips)
            {
                var bytes = backend.ReadEntryBytes(clip.Entry);
                var animation = PspCutAnimationCatalog.DecodeGlobal(map, clip,
                    checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12))));
                long clipQ = 0, clipT = 0;
                foreach (var track in animation.BoneTracks)
                {
                    var q = Assert.IsType<int[]>(track.SourceRotationTicks);
                    var t = Assert.IsType<int[]>(track.SourceTranslationTicks);
                    var signs = Assert.IsType<bool[]>(track.SourceRotationWNegative);
                    var xyz = Assert.IsType<Vector3[]>(track.SourceRotationComponents);
                    Assert.Equal(track.RotationKeys.Length, q.Length);
                    Assert.Equal(track.TranslationKeys.Length, t.Length);
                    Assert.Equal(q.Length, signs.Length);
                    Assert.Equal(q.Length, xyz.Length);
                    for (var index = 0; index < q.Length; index++)
                    {
                        Assert.InRange(q[index], 0, 16383);
                        Assert.Equal(q[index] / 60f, track.RotationKeys[index].Time);
                        // Compact/table components are integer multiples of
                        // 1/16384, so this path never loses nonzero XYZ to the
                        // portable zero threshold. Preserve the original basis.
                        var rotation = track.RotationKeys[index].Rotation;
                        Assert.Equal(xyz[index], new Vector3(-rotation.X, -rotation.Y, -rotation.Z));
                    }

                    for (var index = 0; index < t.Length; index++)
                    {
                        Assert.InRange(t[index], 0, 32767);
                        Assert.Equal(t[index] / 60f, track.TranslationKeys[index].Time);
                    }

                    if (q.Length == 0)
                    {
                        emptyQTracks++;
                    }

                    clipQ += q.Length;
                    clipT += t.Length;
                    tracks++;
                }

                Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)), clipQ);
                Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)), clipT);
                qTicks += clipQ;
                tTicks += clipT;
                clips++;
            }
        }

        output.WriteLine($"{clips} clips, {tracks} tracks, {qTicks} Q / {tTicks} T source ticks, " +
                         $"{emptyQTracks} authored empty Q tracks");
        Assert.Equal(4629, clips);
        Assert.True(qTicks > 0 && tTicks > 0 && emptyQTracks > 0);
    }

    [CorpusFact]
    public void AllPhysicalRemixObjectStreams_RetainRawHeadersAndFloatXYZExactly()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var directory = Path.Combine(paths.SampleBuildsDir!, Build,
            "PSP_GAME", "USRDIR", "datap", "cutscenes");
        Assert.SkipWhen(!Directory.Exists(directory), "Remix CUT fixtures unavailable");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);
        long objects = 0, qTicks = 0, tTicks = 0;
        foreach (var file in files)
        {
            var backend = ArchiveAssetBackend.TryOpenIncludingCut(file)
                          ?? throw new InvalidDataException("Invalid fixture CUT");
            using var fileSystem = backend.FileSystem;
            foreach (var entry in backend.Entries.Where(entry =>
                         entry.Name.EndsWith(".oba", StringComparison.OrdinalIgnoreCase)))
            {
                var bytes = backend.ReadEntryBytes(entry);
                var animation = SkaFile.ParseLegacyExact(bytes);
                var count = animation.BoneTracks.Length;
                var wide = (animation.Flags & SkaFile.FlagHiResFramePointers) != 0;
                var qOffset = (28 + count * (wide ? 8 : 6) + 3) & ~3;
                var tOffset = checked(qOffset + 16 *
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
                var qEnd = tOffset;
                foreach (var track in animation.BoneTracks)
                {
                    var q = Assert.IsType<int[]>(track.SourceRotationTicks);
                    var t = Assert.IsType<int[]>(track.SourceTranslationTicks);
                    var signs = Assert.IsType<bool[]>(track.SourceRotationWNegative);
                    var xyz = Assert.IsType<Vector3[]>(track.SourceRotationComponents);
                    Assert.Equal(track.RotationKeys.Length, q.Length);
                    Assert.Equal(q.Length, signs.Length);
                    Assert.Equal(q.Length, xyz.Length);
                    Assert.Equal(track.TranslationKeys.Length, t.Length);
                    for (var index = 0; index < q.Length; index++, qOffset += 16)
                    {
                        var header = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(qOffset));
                        Assert.Equal(header & 0x7FFF, q[index]);
                        Assert.Equal((header & 0x8000) != 0, signs[index]);
                        Assert.Equal(new Vector3(BitConverter.ToSingle(bytes, qOffset + 4),
                            BitConverter.ToSingle(bytes, qOffset + 8),
                            BitConverter.ToSingle(bytes, qOffset + 12)), xyz[index]);
                        Assert.InRange(q[index], 0, 16383);
                        Assert.Equal(q[index] / 60f, track.RotationKeys[index].Time);
                    }

                    for (var index = 0; index < t.Length; index++, tOffset += 16)
                    {
                        Assert.Equal(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(tOffset)), t[index]);
                        Assert.Equal(t[index] / 60f, track.TranslationKeys[index].Time);
                    }

                    qTicks += q.Length;
                    tTicks += t.Length;
                }

                Assert.Equal(qEnd, qOffset);
                Assert.Equal(bytes.Length, tOffset);
                objects++;
            }
        }

        output.WriteLine($"{objects} OBA streams, {qTicks} raw Q / {tTicks} raw T timestamps");
        Assert.Equal(689, objects);
        Assert.True(qTicks > 0 && tTicks > 0);
    }

    private static byte[] BuildClip(uint flags, int[] qTicks, int[] tTicks)
    {
        using var qBuffer = new MemoryStream();
        using (var writer = new BinaryWriter(qBuffer, Encoding.UTF8, true))
        {
            foreach (var tick in qTicks)
            {
                if ((flags & 0x100) != 0)
                {
                    writer.Write((ushort)tick);
                }

                writer.Write((ushort)(0x8000 | ((flags & 0x100) != 0 ? 0 : tick)));
                if ((flags & 0x8000) != 0)
                {
                    writer.Write((byte)0xC2);
                    writer.Write((byte)3);
                    writer.Write((byte)2);
                }
                else
                {
                    writer.Write((short)-15872);
                    writer.Write((short)768);
                    writer.Write((short)512);
                }
            }
        }

        using var tBuffer = new MemoryStream();
        using (var writer = new BinaryWriter(tBuffer, Encoding.UTF8, true))
        {
            foreach (var tick in tTicks)
            {
                writer.Write((byte)(tick <= 63 ? 0x40 | tick : 0));
                if (tick > 63)
                {
                    writer.Write((ushort)tick);
                }

                writer.Write((short)-32);
                writer.Write((short)64);
                writer.Write((short)96);
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
        {
            writer.Write(1u);
            writer.Write(flags);
            writer.Write(1200f);
            writer.Write(1u);
            writer.Write((uint)qTicks.Length);
            writer.Write((uint)tTicks.Length);
            writer.Write(0u);
            writer.Write((uint)qBuffer.Length);
            writer.Write((uint)tBuffer.Length);
            writer.Write((ushort)qBuffer.Length);
            writer.Write((ushort)tBuffer.Length);
            writer.Write(qBuffer.ToArray());
            writer.Write(tBuffer.ToArray());
        }

        return buffer.ToArray();
    }

    private static byte[] BuildObjectClip(uint flags, bool empty = false)
    {
        int[] ticks = empty ? [] : [0, 63, 127];
        Vector3[] xyz = [Vector3.Zero, new(1e-6f, -2e-6f, 3e-6f), Vector3.UnitX];
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
        {
            writer.Write(1u);
            writer.Write(flags);
            writer.Write(127 / 60f);
            writer.Write(1u);
            writer.Write((uint)ticks.Length);
            writer.Write((uint)ticks.Length);
            writer.Write(0u);
            writer.Write(0xB2B6F5AEu);
            if ((flags & SkaFile.FlagHiResFramePointers) != 0)
            {
                writer.Write((ushort)ticks.Length);
                writer.Write((ushort)ticks.Length);
            }
            else
            {
                writer.Write((byte)ticks.Length);
                writer.Write((byte)ticks.Length);
            }

            while ((buffer.Position & 3) != 0)
            {
                writer.Write((byte)0);
            }

            for (var index = 0; index < ticks.Length; index++)
            {
                writer.Write((ushort)(ticks[index] | (index % 2 == 0 ? 0x8000 : 0)));
                writer.Write((ushort)0);
                writer.Write(xyz[index].X);
                writer.Write(xyz[index].Y);
                writer.Write(xyz[index].Z);
            }

            foreach (var tick in ticks)
            {
                writer.Write((ushort)tick);
                writer.Write((ushort)0);
                writer.Write(1.25f);
                writer.Write(-2.5f);
                writer.Write(3.75f);
            }
        }

        return buffer.ToArray();
    }
}
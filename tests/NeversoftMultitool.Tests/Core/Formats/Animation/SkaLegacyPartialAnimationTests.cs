using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaLegacyPartialAnimationTests
{
    [Theory]
    [InlineData(0x068B4000u)]
    [InlineData(0x068B5000u)]
    [InlineData(0x068BC000u)]
    public void PartialMask_PreservesFullBoneIndicesAndSuppressesOnlyInactiveTracks(uint flags)
    {
        // Both serialized tracks contain keys. Runtime ignores bone zero but
        // still advances its stream sizes. High unused mask bits are ignored.
        var animation = SkaFile.Parse(Build(flags, mask: 0xFFFFFFFE));

        Assert.Equal(2, animation.BoneTracks.Length);
        Assert.Equal(0, animation.BoneTracks[0].BoneIndex);
        Assert.Empty(animation.BoneTracks[0].RotationKeys);
        Assert.Empty(animation.BoneTracks[0].TranslationKeys);
        Assert.Equal(1, animation.BoneTracks[1].BoneIndex);
        var rotation = Assert.Single(animation.BoneTracks[1].RotationKeys).Rotation;
        Assert.Equal(-0.25f, rotation.X);
        Assert.Equal(0.5f, rotation.Y);
        Assert.Equal(-0.125f, rotation.Z);
        Assert.Equal(1f, Assert.Single(animation.BoneTracks[1].TranslationKeys).Translation.X);
    }

    [Theory]
    [InlineData(0x068B4000u)]
    [InlineData(0x068BC000u)]
    public void AllInactiveMask_LeavesTheFullTrackArrayEmptyWithoutRenumbering(uint flags)
    {
        var animation = SkaFile.Parse(Build(flags, mask: 0xFFFFFFFC));

        Assert.Equal(2, animation.BoneTracks.Length);
        Assert.All(animation.BoneTracks, track =>
        {
            Assert.Empty(track.RotationKeys);
            Assert.Empty(track.TranslationKeys);
        });
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(0xFFFFFFFFu)]
    public void InvalidOriginalBoneCount_CannotUndercoverTracksOrOverrunFile(uint originalBones)
    {
        var data = Build(0x068BC000, mask: 3);
        Write(data, 44, originalBones);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Theory]
    [InlineData(44)]
    [InlineData(47)]
    [InlineData(48)]
    [InlineData(51)]
    public void TruncatedPartialPrelude_IsRejectedBeforeReadingStreams(int end)
    {
        var data = Build(0x068BC000, mask: 3);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data[..end]));
    }

    [Fact]
    public void MaskedOutKeys_StillParticipateInSerializedCountValidation()
    {
        var data = Build(0x068BC000, mask: 0);
        Write(data, 16, 1); // Two serialized Q keys, even though neither is active.

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Theory]
    [InlineData(0x06810000u)]
    [InlineData(0x06834000u)]
    [InlineData(0x06835000u)]
    [InlineData(0x0683C000u)]
    [InlineData(0x0683D000u)]
    public void NonpartialLooseProfiles_DoNotReadAnExtraPrelude(uint flags)
    {
        var animation = SkaFile.Parse(Build(flags, mask: 0));

        Assert.Equal(2, animation.BoneTracks.Length);
        Assert.All(animation.BoneTracks, track => Assert.Single(track.RotationKeys));
    }

    private static byte[] Build(uint flags, uint mask)
    {
        byte[] q = (flags & 0x8000) != 0
            ? [0, 0, 0x10, 0xE0, 0x08]
            : [0, 0, 0, 0x10, 0, 0xE0, 0, 0x08];
        byte[] t = [0x40, 32, 0, 0, 0, 0, 0];
        var partial = (flags & SkaFile.FlagPartialAnim) != 0;
        var streamStart = partial ? 52 : 44;
        var data = new byte[(streamStart + 2 * (q.Length + t.Length) + 3) & ~3];
        Write(data, 0, 1);
        Write(data, 4, flags);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), 1f);
        Write(data, 12, 2);
        Write(data, 16, 2);
        Write(data, 20, 2);
        Write(data, 28, (uint)(2 * q.Length));
        Write(data, 32, (uint)(2 * t.Length));
        for (var bone = 0; bone < 2; bone++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(36 + 2 * bone), (ushort)q.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(40 + 2 * bone), (ushort)t.Length);
            q.CopyTo(data, streamStart + bone * q.Length);
            t.CopyTo(data, streamStart + 2 * q.Length + bone * t.Length);
        }
        if (partial)
        {
            Write(data, 44, 2);
            Write(data, 48, mask);
        }
        return data;
    }

    private static void Write(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
}

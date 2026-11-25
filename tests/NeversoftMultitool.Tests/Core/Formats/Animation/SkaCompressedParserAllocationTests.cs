using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaCompressedParserAllocationTests
{
    [Fact]
    public void ParseCompressed_TTrackCannotBorrowBytesBeyondDeclaredAllocation()
    {
        var data = BuildSingleTranslationTrack(0);

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));

        Assert.Contains("T size table totals 7 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("allocation 0", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseCompressed_ExactDeclaredTAllocationDecodesTrack()
    {
        var animation = SkaFile.Parse(BuildSingleTranslationTrack(7));

        var track = Assert.Single(animation.BoneTracks);
        Assert.Empty(track.RotationKeys);
        var key = Assert.Single(track.TranslationKeys);
        Assert.Equal(0f, key.Time);
        Assert.Equal(Vector3.Zero, key.Translation);
    }

    [Fact]
    public void ExactThug2LooseFileAllowsOnlyTheZeroBytesToTheNextWord()
    {
        var data = BuildSingleTranslationTrack(7);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x06834000u);
        // The key ends at byte 47. The original loose files may retain the
        // native cursor's one-byte advance here; it belongs to no key.
        Assert.Empty(SkaFile.ParseLegacyExact(data).CustomKeys);
        Assert.Empty(SkaFile.ParseLegacyExact([.. data, 0]).CustomKeys);
        Assert.Throws<InvalidDataException>(() => SkaFile.ParseLegacyExact([.. data, 1]));
        Assert.Throws<InvalidDataException>(() => SkaFile.ParseLegacyExact([.. data, 0, 0]));
        Assert.Throws<InvalidDataException>(() => SkaFile.ParseLegacyExact([.. data, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void ExactThug2LooseFileAlignsBeforeTheFirstCustomRecord()
    {
        var data = BuildSingleTranslationTrack(7);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x06834000u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 1);
        var aligned = new byte[64];
        data.CopyTo(aligned, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(aligned.AsSpan(48), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(aligned.AsSpan(52), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(aligned.AsSpan(56), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(aligned.AsSpan(60), 0x12345678);
        var key = Assert.Single(SkaFile.ParseLegacyExact(aligned).CustomKeys);
        Assert.Equal(2u, key.Timestamp);
        Assert.Equal(0x12345678u, key.ScriptQbKey);
        var ordinaryKey = Assert.Single(SkaFile.Parse(aligned).CustomKeys);
        Assert.Equal(key.Timestamp, ordinaryKey.Timestamp);
        Assert.Equal(key.ScriptQbKey, ordinaryKey.ScriptQbKey);

        // Unpadded legacy events already accepted by the ordinary parser remain valid.
        byte[] unpadded = [.. data, .. aligned.AsSpan(48)];
        Assert.Equal(key.ScriptQbKey, Assert.Single(SkaFile.Parse(unpadded).CustomKeys).ScriptQbKey);
        Assert.Equal(key.ScriptQbKey, Assert.Single(SkaFile.ParseLegacyExact(unpadded).CustomKeys).ScriptQbKey);

        aligned[47] = 0xCD;
        Assert.Throws<InvalidDataException>(() => SkaFile.ParseLegacyExact(aligned));
    }

    private static byte[] BuildSingleTranslationTrack(uint tAllocationSize)
    {
        var data = new byte[47];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 1); // version
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 1u << 23); // USECOMPRESSTABLE
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12, 4), 1); // numBones
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20, 4), 1); // numTKeys
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32, 4), tAllocationSize);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(38, 2), 7); // bone 0 T byte size

        // Short timestamp 0 followed by three direct s16 zero components.
        data[40] = 0x40;
        return data;
    }
}

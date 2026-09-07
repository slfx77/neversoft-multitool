using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaRemixCompressedParserTests
{
    private const uint RemixFlags = 0x06919000;
    private const uint RemixTimestampFlags = 0x06919100;
    private const uint ClassicPs2Flags = 0x06911000;
    private const uint ClassicLiteralFlags = 0x06901000;
    private static readonly byte[] DirectQ = [0x3C, 0x00, 0x10, 0xE0, 0x08];
    private static readonly byte[] DirectT = [0x45, 0x20, 0x00, 0xC0, 0xFF, 0x60, 0x00];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectCompactQ_UsesSignedHighBytesAndHeaderWSign(bool negativeW)
    {
        var q = DirectQ.ToArray();
        if (negativeW)
            q[1] |= 0x80;

        var animation = SkaFile.Parse(OneBone(q));

        Assert.Equal(1u, animation.Version);
        Assert.Equal(RemixFlags, animation.Flags);
        Assert.Equal(2f, animation.Duration);
        var key = Assert.Single(Assert.Single(animation.BoneTracks).RotationKeys);
        Assert.Equal(1f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f), negativeW);
    }

    [Fact]
    public void WholeQTableLookup_UsesUnsignedIndexAndXyzColumns()
    {
        var key = SingleQ(SkaFile.Parse(OneBone([0x3C, 0x40, 0xFE]), CreateTable()));

        Assert.Equal(1f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f));
    }

    [Theory]
    [InlineData(0, 0x2000)]
    [InlineData(1, 0x1000)]
    [InlineData(2, 0x0800)]
    public void VariableQ_OnlySelectedLaneUsesTheFourthScalarTableColumn(int lane, ushort laneFlag)
    {
        byte[] q = [0, 0, 0xF0, 0x20, 0x08];
        BinaryPrimitives.WriteUInt16LittleEndian(q, (ushort)(0x4000 | laneFlag | 9));
        q[2 + lane] = 7;
        var expected = new[] { 0.25f, -0.5f, -0.125f };
        expected[lane] = -0.25f; // Q48[7].Scalar = +4096, then shared IR conjugation.

        var key = SingleQ(SkaFile.Parse(OneBone(q), CreateTable()));

        Assert.Equal(9f / 60f, key.Time);
        AssertRotation(key, new Vector3(expected[0], expected[1], expected[2]));
    }

    [Fact]
    public void AllVariableQLanes_UseTheirIndependentScalarIndices()
    {
        var key = SingleQ(SkaFile.Parse(OneBone([5, 0x78, 7, 8, 9]), CreateTable()));

        Assert.Equal(5f / 60f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f));
    }

    [Fact]
    public void CompactQAndClassicDirectT_DoNotRequireACompressionTable()
    {
        var track = Assert.Single(SkaFile.Parse(OneBone(DirectQ, DirectT, tKeys: 1)).BoneTracks);

        AssertRotation(Assert.Single(track.RotationKeys), new Vector3(-0.25f, 0.5f, -0.125f));
        var translation = Assert.Single(track.TranslationKeys);
        Assert.Equal(5f / 60f, translation.Time);
        Assert.Equal(new Vector3(1f, -2f, 3f), translation.Translation);
    }

    [Theory]
    [InlineData(0, "Q48")]
    [InlineData(1, "Q48")]
    [InlineData(2, "T48")]
    public void MissingTable_RejectsOnlyRecordsThatActuallyLookup(int kind, string tableName)
    {
        var data = kind switch
        {
            0 => OneBone([0, 0x40, 0xFE]),
            1 => OneBone([0, 0x60, 7, 0x20, 0x08]),
            _ => OneBone([], [0xC5, 0xFE], qKeys: 0, tKeys: 1)
        };

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));

        Assert.Contains(tableName, exception.Message);
        Assert.Single(SkaFile.Parse(data, CreateTable()).BoneTracks);
    }

    [Fact]
    public void CompactFamily_TLookupRetainsClassicXyzAndScale()
    {
        var track = Assert.Single(SkaFile.Parse(
            OneBone([], [0xC5, 0xFE], qKeys: 0, tKeys: 1), CreateTable()).BoneTracks);

        Assert.Empty(track.RotationKeys);
        var key = Assert.Single(track.TranslationKeys);
        Assert.Equal(5f / 60f, key.Time);
        Assert.Equal(new Vector3(-1f, 2f, -3f), key.Translation);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Bit8Timestamp_UsesSeparate15BitsForEveryQEncodingAndKeepsHeaderSign(
        int encoding, bool negativeW)
    {
        var record = encoding switch
        {
            0 => DirectQ.ToArray(),
            1 => new byte[] { 0x3C, 0x40, 0xFE },
            _ => new byte[] { 0x3C, 0x78, 7, 8, 9 }
        };
        if (negativeW)
            record[1] |= 0x80;
        // The separate word has its own top bit set. It is masked from time,
        // not used as W sign; the low header bits deliberately say a different time.
        byte[] q = [0x34, 0x92, .. record];
        var data = OneBone(q, DirectT, flags: RemixTimestampFlags, tKeys: 1, duration: 90f);

        var track = Assert.Single(SkaFile.Parse(data, CreateTable()).BoneTracks);

        var key = Assert.Single(track.RotationKeys);
        Assert.Equal(0x1234 / 60f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f), negativeW);
        Assert.Equal(5f / 60f, Assert.Single(track.TranslationKeys).Time);
    }

    [Fact]
    public void ClassicPs2Flag16_DirectQRemainsThreeSignedInt16Components()
    {
        byte[] q = [5, 0, 0, 0x10, 0, 0xE0, 0, 0x08];

        var key = SingleQ(SkaFile.Parse(OneBone(q, flags: ClassicPs2Flags)));

        Assert.Equal(5f / 60f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f));
    }

    [Fact]
    public void ClassicBit16Clear_NarrowQRemainsUnsignedLiteralEvenWithATable()
    {
        byte[] q = [5, 0x78, 0x80, 0xFE, 0xFF];

        var key = SingleQ(SkaFile.Parse(OneBone(q, flags: ClassicLiteralFlags), CreateTable()));

        Assert.Equal(5f / 60f, key.Time);
        AssertRotation(key, new Vector3(-128f / 16384f, -254f / 16384f, -255f / 16384f));
    }

    [Fact]
    public void ClassicPs2Flag16_NarrowScalarAndWideLiteralLanesKeepIndependentWidths()
    {
        // Bit 15 is clear: X/Z stay signed s16 literals, but bit 16 makes the
        // narrow Y byte an index into Q48's fourth signed-halfword column.
        byte[] q = [9, 0x50, 0, 0x10, 8, 0, 0x08];

        var key = SingleQ(SkaFile.Parse(OneBone(q, flags: ClassicPs2Flags), CreateTable()));

        Assert.Equal(9f / 60f, key.Time);
        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    public void CompactFlags_RequireTheProvenVersion(uint version)
    {
        // A whole-Q lookup is valid under either grammar, so success cannot be
        // prevented accidentally by a compact/direct payload width mismatch.
        var data = OneBone([0, 0x40, 0xFE]);
        BinaryPrimitives.WriteUInt32LittleEndian(data, version);

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data, CreateTable()));

        Assert.Contains("unsupported compact family", exception.Message);
    }

    [Theory]
    [InlineData(0x06919001u)]
    [InlineData(0x06919400u)]
    [InlineData(0x06909000u)]
    public void UnprovenCompactFlagCombinations_DoNotFallThroughToClassicKeys(uint flags)
    {
        var data = OneBone([0, 0x40, 0xFE], flags: flags);

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data, CreateTable()));

        Assert.Contains("unsupported compact family", exception.Message);
    }

    [Theory]
    [InlineData(0xBF800000u)] // negative duration
    [InlineData(0x7FC00000u)] // NaN
    [InlineData(0x7F800000u)] // +Infinity
    [InlineData(0xFF800000u)] // -Infinity
    public void CompactFamily_RequiresFiniteNonnegativeDuration(uint durationBits)
    {
        var data = OneBone(DirectQ);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), durationBits);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(6, true)]
    public void TruncatedQRecord_CannotBorrowFollowingBoneOrTStream(int kind, bool followingQBone)
    {
        var flags = kind >= 4 ? RemixTimestampFlags : RemixFlags;
        byte[] partial = kind switch
        {
            0 => [0x3C],                         // incomplete header
            1 => [0x3C, 0x00, 0x10, 0xE0],      // missing direct Z
            2 => [0, 0x40],                      // missing whole-Q index
            3 => [0, 0x78, 7, 8],               // missing scalar Z index
            4 => [0x34],                         // incomplete separate timestamp
            5 => [0x34, 0x12, 0x3C],             // incomplete header after timestamp
            _ => [0x34, 0x12, 0x3C, 0, 0x10, 0xE0] // missing direct Z after timestamp
        };
        byte[] nextQ = kind >= 4 ? [0, 0, .. DirectQ] : DirectQ;
        var data = followingQBone
            ? BuildClip(flags, [partial, nextQ], [[], []], 2, 0)
            : BuildClip(flags, [partial], [DirectT], 1, 1);

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data, CreateTable()));

        Assert.Contains("track", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void TruncatedTRecord_CannotBorrowFollowingBone(int firstSize)
    {
        var data = BuildClip(RemixFlags, [[], []], [DirectT[..firstSize], DirectT], 0, 2);

        var exception = Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));

        Assert.Contains("track", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(28, 4)]
    [InlineData(28, 6)]
    [InlineData(32, 6)]
    [InlineData(32, 8)]
    public void DeclaredAllocations_MustExactlyEqualPerBoneSizes(int fieldOffset, uint allocation)
    {
        var data = OneBone(DirectQ, DirectT, tKeys: 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(fieldOffset), allocation);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(16, 2)]
    [InlineData(20, 0)]
    [InlineData(20, 2)]
    public void DeclaredKeyCounts_MustExactlyEqualDecodedKeys(int fieldOffset, uint count)
    {
        var data = OneBone(DirectQ, DirectT, tKeys: 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(fieldOffset), count);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Fact]
    public void DeclaredStreams_CannotOverrunTruncatedPayload()
    {
        var data = OneBone(DirectQ, DirectT, tKeys: 1);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data[..^1]));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(0x40000000u)]
    [InlineData(0x7FFFFFFFu)]
    [InlineData(0xFFFFFFFFu)]
    public void ImpossibleCustomCount_IsRejectedBeforeAllocatingRecords(uint count)
    {
        var data = OneBone(DirectQ, terminalPadding: 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), count);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ExactEofOrCompleteZeroTerminalAlignment_IsAccepted(int padding)
    {
        var key = SingleQ(SkaFile.Parse(OneBone(DirectQ, terminalPadding: padding)));

        AssertRotation(key, new Vector3(-0.25f, 0.5f, -0.125f));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void TrailingBytes_OutsideTheExactAlignmentExtent_AreRejected(int padding)
    {
        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(OneBone(DirectQ, terminalPadding: padding)));
    }

    [Fact]
    public void NonzeroTerminalAlignment_IsRejected()
    {
        var data = OneBone(DirectQ, terminalPadding: 3);
        data[^1] = 1;

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    [Fact]
    public void AlignmentPadding_CannotBeMisdeclaredAsQAllocationSlack()
    {
        var data = OneBone(DirectQ, terminalPadding: 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 8);

        Assert.Throws<InvalidDataException>(() => SkaFile.Parse(data));
    }

    private static SkaRotationKey SingleQ(SkaAnimation animation) =>
        Assert.Single(Assert.Single(animation.BoneTracks).RotationKeys);

    private static void AssertRotation(SkaRotationKey key, Vector3 expectedXyz, bool negativeW = false)
    {
        Assert.Equal(expectedXyz, new Vector3(key.Rotation.X, key.Rotation.Y, key.Rotation.Z));
        var expectedW = MathF.Sqrt(1f - expectedXyz.LengthSquared());
        Assert.Equal(negativeW ? -expectedW : expectedW, key.Rotation.W, precision: 6);
    }

    private static byte[] OneBone(
        byte[] q, byte[]? t = null, uint flags = RemixFlags,
        uint qKeys = 1, uint tKeys = 0, int terminalPadding = 0, float duration = 2f) =>
        BuildClip(flags, [q], [t ?? []], qKeys, tKeys, terminalPadding, duration);

    private static byte[] BuildClip(
        uint flags, byte[][] qTracks, byte[][] tTracks, uint qKeys, uint tKeys,
        int terminalPadding = 0, float duration = 2f)
    {
        Assert.Equal(qTracks.Length, tTracks.Length);
        var boneCount = qTracks.Length;
        var qStart = 36 + 4 * boneCount;
        var qAllocation = qTracks.Sum(static track => track.Length);
        var tAllocation = tTracks.Sum(static track => track.Length);
        var data = new byte[qStart + qAllocation + tAllocation + terminalPadding];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), flags);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), duration);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), (uint)boneCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), qKeys);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), tKeys);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), (uint)qAllocation);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), (uint)tAllocation);
        var qOffset = qStart;
        var tOffset = qStart + qAllocation;
        for (var i = 0; i < boneCount; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(36 + 2 * i), (ushort)qTracks[i].Length);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(36 + 2 * boneCount + 2 * i),
                (ushort)tTracks[i].Length);
            qTracks[i].CopyTo(data, qOffset);
            tTracks[i].CopyTo(data, tOffset);
            qOffset += qTracks[i].Length;
            tOffset += tTracks[i].Length;
        }
        return data;
    }

    private static SkaCompressTable CreateTable()
    {
        var q = new byte[2048];
        var t = new byte[2048];
        WriteTableEntry(q, 7, -1234, 2345, -3456, 4096);
        WriteTableEntry(q, 8, 1234, -2345, 3456, -8192);
        WriteTableEntry(q, 9, -2345, 3456, -4567, 2048);
        WriteTableEntry(q, 0xFE, 4096, -8192, 2048, -12345);
        WriteTableEntry(t, 0xFE, -32, 64, -96, 12345);
        return Assert.IsType<SkaCompressTable>(SkaCompressTable.TryLoad(q, t));
    }

    private static void WriteTableEntry(byte[] bytes, int index, short x, short y, short z, short scalar)
    {
        var entry = bytes.AsSpan(index * 8, 8);
        BinaryPrimitives.WriteInt16LittleEndian(entry, x);
        BinaryPrimitives.WriteInt16LittleEndian(entry[2..], y);
        BinaryPrimitives.WriteInt16LittleEndian(entry[4..], z);
        BinaryPrimitives.WriteInt16LittleEndian(entry[6..], scalar);
    }
}

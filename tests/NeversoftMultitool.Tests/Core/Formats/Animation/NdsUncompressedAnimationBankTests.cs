// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class NdsUncompressedAnimationBankTests
{
    [Fact]
    public void IndexReadsOnlyMetadataAndExcludesAlignedPadding()
    {
        var bytes = CreatePaddedBank();
        using var input = new MetadataOnlyStream(bytes, 0x40);
        Assert.True(NdsUncompressedAnimationBank.TryReadIndex(input, out var bank,
            TestContext.Current.CancellationToken));

        Assert.Equal<int>([1, 2, 2], bank.FrameCounts);
        Assert.Equal<byte>([6], bank.RotationJointIds);
        Assert.Equal<byte>([9], bank.TranslationJointIds);
        Assert.Equal<byte>([4], bank.ScaleJointIds);
        Assert.Equal(0x40, input.Position);
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData(0x24, 0)] // A cumulative endpoint goes backwards.
    [InlineData(0x28, 6)] // An interval exceeds the actual payload.
    [InlineData(0x28, 4)] // The table never accounts for the final frame.
    [InlineData(0x2C, 1)] // Nonzero data after the final interval is not padding.
    public void IndexRejectsInvalidIntervalsAndPadding(int offset, int value)
    {
        var bytes = CreatePaddedBank();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
        using var input = new MemoryStream(bytes, writable: false);
        Assert.False(NdsUncompressedAnimationBank.TryReadIndex(input, out _,
            TestContext.Current.CancellationToken));
        Assert.False(NdsUncompressedAnimationBank.TryReadClip(input, 0, out _,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void IndexRejectsPartialPayloadFramesAndHonorsCancellation()
    {
        var bytes = CreatePaddedBank();
        using var truncated = new MemoryStream(bytes[..^1], writable: false);
        Assert.False(NdsUncompressedAnimationBank.TryReadIndex(truncated, out _,
            TestContext.Current.CancellationToken));
        using var input = new MetadataOnlyStream(bytes, 0x40);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            NdsUncompressedAnimationBank.TryReadIndex(input, out _, canceled.Token));
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public void ReadsOnlyTheSelectedPhysicalFramesAndPreservesChannelOrder()
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input);
        writer.Write(0x756E636Fu);
        writer.Write(2); // Rotation channels
        writer.Write(1); // Translation channels
        writer.Write(1); // Scale channels
        writer.Write(40); // Bytes per physical frame
        writer.Write(0x20); // Clip end table
        writer.Write(0x2C); // Frame data
        writer.Write((byte)6);
        writer.Write((byte)2);
        writer.Write((byte)9);
        writer.Write((byte)4);
        writer.Write(1);
        writer.Write(3);
        writer.Write(5);

        // Clip 1 is the nonzero physical interval [1, 3) within these five frames.
        for (var frame = 0; frame < 5; frame++)
        {
            writer.Write((short)(-200 - frame));
            writer.Write((short)300);
            writer.Write((short)600);
            writer.Write((short)4000);
            writer.Write((short)250);
            writer.Write((short)(-700 - frame));
            writer.Write((short)-900);
            writer.Write((short)3800);
            writer.Write(50_000 + frame);
            writer.Write(-60_000 - frame);
            writer.Write(12_000);
            writer.Write(4096 + frame);
            writer.Write(8192);
            writer.Write(2048);
        }

        writer.Flush();
        Assert.True(NdsUncompressedAnimationBank.TryReadClip(input, 1, out var clip,
            TestContext.Current.CancellationToken));

        Assert.Equal(2, clip.FrameCount);
        Assert.Equal<byte>([6, 2], clip.Rotations.Select(channel => channel.JointId));
        Assert.Equal([new NdsAnimationKey(0, 0, -201, 300, 600, 4000), new(1, 0, -202, 300, 600, 4000)],
            clip.Rotations[0].Samples);
        Assert.Equal([new NdsAnimationKey(0, 0, 250, -701, -900, 3800), new(1, 0, 250, -702, -900, 3800)],
            clip.Rotations[1].Samples);
        var translation = Assert.Single(clip.Translations);
        Assert.Equal(9, translation.JointId);
        Assert.Equal([new NdsAnimationKey(0, 0, 50_001, -60_001, 12_000, 0), new(1, 0, 50_002, -60_002, 12_000, 0)],
            translation.Samples);
        var scale = Assert.Single(clip.Scales);
        Assert.Equal(4, scale.JointId);
        Assert.Equal([new NdsAnimationKey(0, 0, 4097, 8192, 2048, 0), new(1, 0, 4098, 8192, 2048, 0)], scale.Samples);
    }

    private static byte[] CreatePaddedBank()
    {
        var bytes = new byte[0x40 + 5 * 32];
        int[] header = [0x756E636F, 1, 1, 1, 32, 0x20, 0x40];
        for (var index = 0; index < header.Length; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * sizeof(int)), header[index]);
        }
        bytes[0x1C] = 6;
        bytes[0x1D] = 9;
        bytes[0x1E] = 4;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x20), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x24), 3);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x28), 5);
        return bytes;
    }

    private sealed class MetadataOnlyStream(byte[] bytes, int payload) : MemoryStream(bytes, writable: false)
    {
        public override int Read(Span<byte> buffer)
        {
            Assert.True(Position + buffer.Length <= payload, "Index acquisition must not read frame samples.");
            return base.Read(buffer);
        }
    }
}

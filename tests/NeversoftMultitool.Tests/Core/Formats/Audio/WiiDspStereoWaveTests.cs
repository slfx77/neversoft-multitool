using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class WiiDspStereoWaveTests
{
    [Fact]
    public void WriteInterleavesTheTwoIndependentChannelsThroughThePartialFinalFrame()
    {
        using var left = new MemoryStream(DspAudioSourceTests.BuildData(), writable: false);
        var rightBytes = DspAudioSourceTests.BuildData();
        rightBytes.AsSpan(WiiDspAudio.HeaderSize).Clear();
        rightBytes.AsSpan(WiiDspAudio.HeaderSize + 1, 7).Fill(0x87);
        using var right = new MemoryStream(rightBytes, writable: false);
        using var output = new MemoryStream();

        WiiDspStereoWave.Write(output, left, right, TestContext.Current.CancellationToken);

        var wave = output.ToArray();
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(32_000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        var expectedLeft = DspAudioSourceTests.LiteralPcm();
        Assert.Equal(44 + expectedLeft.Length * 4, wave.Length);
        for (var frame = 0; frame < expectedLeft.Length; frame++)
        {
            var expectedRight = frame >= 14 ? 0 : frame % 2 == 0 ? -8 : 7;
            var dataOffset = 44 + frame * 4;
            Assert.Equal(expectedLeft[frame], BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(dataOffset)));
            Assert.Equal((short)expectedRight, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(dataOffset + 2)));
        }

        Assert.True(left.CanRead);
        Assert.True(right.CanRead);
        Assert.True(output.CanWrite);
    }

    [Theory]
    [InlineData(28, 32_000)]
    [InlineData(29, 22_050)]
    public void WriteRejectsMismatchedChannelsBeforePublishingAnyWavBytes(int rightFrames, int rightRate)
    {
        using var left = new MemoryStream(DspAudioSourceTests.BuildData(), writable: false);
        var rightBytes = DspAudioSourceTests.BuildData(rightFrames);
        BinaryPrimitives.WriteInt32BigEndian(rightBytes.AsSpan(8), rightRate);
        using var right = new MemoryStream(rightBytes, writable: false);
        using var output = new MemoryStream();

        Assert.Throws<InvalidDataException>(() =>
            WiiDspStereoWave.Write(output, left, right, TestContext.Current.CancellationToken));

        Assert.Equal(0, output.Length);
        Assert.True(left.CanRead);
        Assert.True(right.CanRead);
    }
}

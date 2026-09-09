using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class XmaRiffAudioTests
{
    [Fact]
    public void WriteWaveHeader_LargestRepresentableBlockCount_PreservesDataAndRiffLengths()
    {
        const int dataSize = 2_147_450_880;
        Span<byte> header = stackalloc byte[XmaRiffAudio.WaveHeaderSize];

        XmaRiffAudio.WriteWaveHeader(header, 2, 48_000, dataSize, 1024);

        Assert.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(header[70..72]));
        Assert.Equal(2_147_450_952u, BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]));
        Assert.Equal((uint)dataSize, BinaryPrimitives.ReadUInt32LittleEndian(header[76..80]));
    }

    [Theory]
    [InlineData(2_147_450_881)]
    [InlineData(int.MaxValue)]
    public void WriteWaveHeader_TooManyBlocks_RejectsWithoutOverflowOrWritingHeader(int dataSize)
    {
        var header = new byte[XmaRiffAudio.WaveHeaderSize];
        Array.Fill(header, (byte)0xA5);
        var before = header.ToArray();

        Assert.Throws<InvalidDataException>(() =>
            XmaRiffAudio.WriteWaveHeader(header, 2, 48_000, dataSize, 1024));

        Assert.Equal(before, header);
    }
}

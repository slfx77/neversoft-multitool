using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class AdxDecoderTests
{
    private const int HeaderSize = 18;
    private const int BlockSize = 18;
    private const int SamplesPerFrame = 32;
    private const int SampleRate = 44100;

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)2)]
    [InlineData((byte)8)]
    [InlineData(byte.MaxValue)]
    public void UnsupportedSampleWidth_IsRejectedBeforeCreatingWav(byte bitsPerSample)
    {
        var data = CreateAdx(true);
        data[6] = bitsPerSample;
        var outputDir = CreateTempPath();

        try
        {
            Assert.Null(AdxDecoder.Probe(data));

            var result = AdxDecoder.ConvertToWav(data, "unsupported-width", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal($"Unsupported ADX bits per sample: {bitsPerSample}", result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_DeclaredFrameWithoutPayload_FailsWithoutOutput()
    {
        var data = CreateAdx(false);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "truncated", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal(
                "ADX payload is truncated: header declares 32 samples per channel " +
                "requiring 18 bytes, but only 0 bytes are available.",
                result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
            Assert.False(File.Exists(Path.Combine(outputDir, "truncated.wav")));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_CompleteZeroFrame_WritesDeclaredSamples()
    {
        var data = CreateAdx(true);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "complete", outputDir);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(108, new FileInfo(Path.Combine(outputDir, "complete.wav")).Length);
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void ConvertToWav_DataOffsetInsideHeader_FailsWithoutOutput()
    {
        var data = CreateAdx(true);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), 0);
        var outputDir = CreateTempPath();

        try
        {
            var result = AdxDecoder.ConvertToWav(data, "bad-offset", outputDir);

            Assert.False(result.Success);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal("Invalid ADX data offset: 4", result.ErrorMessage);
            Assert.False(Directory.Exists(outputDir));
            Assert.False(File.Exists(Path.Combine(outputDir, "bad-offset.wav")));
        }
        finally
        {
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }
        }
    }

    [Fact]
    public void Probe_CompleteFrameReportsDeclaredTimeline()
    {
        var probe = AdxDecoder.Probe(CreateAdx(true));

        Assert.NotNull(probe);
        Assert.Equal(SampleRate, probe.SampleRate);
        Assert.Equal(1, probe.Channels);
        Assert.Equal(SamplesPerFrame, probe.TotalSamples);
        Assert.Equal(SamplesPerFrame / (double)SampleRate, probe.DurationSeconds);
        Assert.Equal(probe.DurationSeconds, AudioDurationProbe.Probe("ADX", CreateAdx(true)));
    }

    [Fact]
    public void Probe_TruncatedDeclaredFrameReturnsNull()
    {
        Assert.Null(AdxDecoder.Probe(CreateAdx(false)));
    }

    private static byte[] CreateAdx(bool includeFrame)
    {
        var data = new byte[HeaderSize + (includeFrame ? BlockSize : 0)];
        BinaryPrimitives.WriteUInt16BigEndian(data, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), HeaderSize - 4);
        data[4] = 3;
        data[5] = BlockSize;
        data[6] = 4;
        data[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), SampleRate);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), SamplesPerFrame);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), 500);
        return data;
    }

    private static string CreateTempPath()
    {
        return Path.Combine(
            Path.GetTempPath(),
            "NsMultitool_AdxDecoder_" + Guid.NewGuid().ToString("N"));
    }
}

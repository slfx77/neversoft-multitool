using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Shares small encoded XA inputs and PCM expectations obtained from the unchanged aggregate decoder.</summary>
internal static class XaPlaybackTestData
{
    /// <summary>Creates a complete single-channel or raw input, preserving a nonzero original identity when requested.</summary>
    /// <param name="kind">The mono, stereo, raw or selected channel-seven layout.</param>
    /// <returns>Immutable test bytes with predictor history crossing encoded windows.</returns>
    internal static byte[] Create(string kind) => kind switch
    {
        "mono" => XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(2, 0, 0x21),
            XaStreamConversionFixture.Audio(2, 0, 0)),
        "low-mono" => XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(2, 4, 0x21),
            XaStreamConversionFixture.Audio(2, 4, 0)),
        "stereo" => XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(2, 5, 0x43),
            XaStreamConversionFixture.Audio(2, 5, 0)),
        "seven" => XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(7, 1, 0x21),
            XaStreamConversionFixture.Audio(7, 1, 0)),
        "raw" => XaStreamConversionFixture.Create(kind),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>Reads PCM from the old aggregate byte decoder, including its existing raw stereo fallback.</summary>
    /// <param name="data">The exact original encoded bytes.</param>
    /// <returns>The complete PCM16 samples and independently written WAV format.</returns>
    internal static (short[] Samples, int SampleRate, int Channels) Reference(byte[] data)
    {
        using var fixture = new XaStreamConversionFixture();
        Assert.True(XaDecoder.ConvertToWav(data, "reference", fixture.Expected).Success);
        var wave = File.ReadAllBytes(Path.Combine(fixture.Expected, "reference.wav"));
        var samples = new short[(wave.Length - 44) / sizeof(short)];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + index * sizeof(short)));
        }
        return (samples, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)),
            BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
    }

    /// <summary>Compares actual floating-point PCM to the legacy signed samples at an exact complete frame boundary.</summary>
    /// <param name="expected">The legacy complete signed samples.</param>
    /// <param name="actual">The actual interleaved sample window.</param>
    /// <param name="startFrame">Its original frame position.</param>
    /// <param name="channels">The independent PCM channel count.</param>
    internal static void AssertSamples(short[] expected, ReadOnlySpan<float> actual, long startFrame, int channels)
    {
        var offset = checked((int)startFrame * channels);
        for (var index = 0; index < actual.Length; index++)
        {
            Assert.Equal(expected[offset + index] / 32768f, actual[index]);
        }
    }
}

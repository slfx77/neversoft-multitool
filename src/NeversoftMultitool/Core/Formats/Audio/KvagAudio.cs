using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Zodiac's KVAG carrier and SSI IMA ADPCM, distinct from Sony VAGp/SPU.</summary>
public static class KvagAudio
{
    private static readonly int[] IndexDelta = [-1, -1, -1, -1, 2, 4, 6, 8];

    private static readonly int[] Steps =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230,
        253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327,
        3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
        11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    ];

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("KVAG"u8);
    }

    public static Info? Probe(ReadOnlySpan<byte> data)
    {
        return ProbeHeader(data, data.Length);
    }

    /// <summary>Applies the original KVAG metadata rules to a header and its completely read input extent.</summary>
    /// <param name="header">At least the first 14 input bytes; no encoded audio is required.</param>
    /// <param name="inputLength">The complete input length, after its source-read boundary has succeeded.</param>
    /// <returns>The original metadata when the declared payload exactly matches the complete extent; otherwise null.</returns>
    /// <remarks>Callers must establish the complete readable extent first. This helper neither opens nor owns an input.</remarks>
    internal static Info? ProbeHeader(ReadOnlySpan<byte> header, long inputLength)
    {
        if (inputLength <= 14 || header.Length < 14 || !HasMagic(header))
        {
            return null;
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var rate = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        var stereo = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        if (size != inputLength - 14 || size > 64 * 1024 * 1024 || rate is < 1 or > 384000 || stereo > 1)
        {
            return null;
        }

        return new Info(rate, stereo + 1, (int)size);
    }

    public static short[] Decode(ReadOnlySpan<byte> data)
    {
        var info = Probe(data) ?? throw new InvalidDataException("Invalid or truncated KVAG audio.");
        var samples = new short[checked(info.EncodedBytes * 2)];
        Span<int> predictors = stackalloc int[2];
        Span<int> indices = stackalloc int[2];
        predictors.Clear();
        indices.Clear();
        for (var i = 0; i < samples.Length; i++)
        {
            // High nibble first; stereo assigns the low nibble to a separate
            // channel state. Mono advances one state for both nibbles.
            var nibble = (i & 1) == 0 ? data[14 + i / 2] >> 4 : data[14 + i / 2] & 15;
            var channel = i % info.Channels;
            var step = Steps[indices[channel]];
            var delta = step >> 3;
            if ((nibble & 1) != 0)
            {
                delta += step >> 2;
            }

            if ((nibble & 2) != 0)
            {
                delta += step >> 1;
            }

            if ((nibble & 4) != 0)
            {
                delta += step;
            }

            predictors[channel] = Math.Clamp(predictors[channel] + ((nibble & 8) != 0 ? -delta : delta),
                short.MinValue, short.MaxValue);
            indices[channel] = Math.Clamp(indices[channel] + IndexDelta[nibble & 7], 0, 88);
            samples[i] = (short)predictors[channel];
        }

        return samples;
    }

    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDirectory,
        int sampleRateOverride = 0)
    {
        try
        {
            var info = Probe(data) ?? throw new InvalidDataException("Invalid or truncated KVAG audio.");
            var path = MobileAudioFormatSupport.PrepareOutputPath(stem, outputDirectory);
            var stagingPath = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.wav");
            try
            {
                WavWriter.WritePcm16(stagingPath, sampleRateOverride > 0 ? sampleRateOverride : info.SampleRate,
                    info.Channels, Decode(data));
                File.Move(stagingPath, path, true);
            }
            finally
            {
                MobileAudioFormatSupport.TryDelete(stagingPath);
            }

            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    public sealed record Info(int SampleRate, int Channels, int EncodedBytes)
    {
        public long SampleFrames => EncodedBytes * 2L / Channels;
        public double DurationSeconds => SampleFrames / (double)SampleRate;
    }
}

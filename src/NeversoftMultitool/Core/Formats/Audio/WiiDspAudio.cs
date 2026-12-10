using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Decodes the headered, mono Nintendo DSP-ADPCM streams used by the Wii
///     builds of Downhill Jam and Proving Ground. These files have no suffix;
///     routing must therefore be based on their complete 0x60-byte header and
///     payload-size identity rather than their names.
/// </summary>
public static partial class WiiDspAudio
{
    public const int HeaderSize = 0x60;
    private const int FrameSize = 8;
    private const int SamplesPerFrame = 14;
    private const int CoefficientOffset = 0x1C;
    private const int InitialPredictorScaleOffset = 0x3E;
    private const int InitialHistory1Offset = 0x40;
    private const int InitialHistory2Offset = 0x42;

    public static bool IsWiiDsp(ReadOnlySpan<byte> data)
    {
        return Probe(data) != null;
    }

    /// <summary>
    ///     Validates the whole stored stream without decoding it. In addition
    ///     to the standard header fields, the declared sample/nibble relation,
    ///     exact file length, initial predictor/scale byte and every frame's
    ///     predictor index must agree.
    /// </summary>
    public static WiiDspAudioProbeResult? Probe(ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadHeader(data, out var header))
        {
            return null;
        }

        var encoded = data[HeaderSize..];
        for (var offset = 0; offset < encoded.Length; offset += FrameSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (encoded[offset] >> 4 > 7)
            {
                return null;
            }
        }

        return new WiiDspAudioProbeResult(
            header.SampleCount,
            header.SampleRate,
            header.IsLooping,
            header.SampleCount / (double)header.SampleRate);
    }

    public static short[] Decode(ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadHeader(data, out var header))
        {
            throw new InvalidDataException("Not a complete Nintendo DSP-ADPCM stream");
        }

        if (header.SampleCount > Array.MaxLength)
        {
            throw new InvalidDataException(
                "DSP PCM exceeds the array-returning decoder limit; use streaming WAV conversion.");
        }

        Span<short> coefficients = stackalloc short[16];
        for (var index = 0; index < coefficients.Length; index++)
        {
            coefficients[index] = BinaryPrimitives.ReadInt16BigEndian(
                data.Slice(CoefficientOffset + index * sizeof(short), sizeof(short)));
        }

        var history1 = (int)BinaryPrimitives.ReadInt16BigEndian(
            data.Slice(InitialHistory1Offset, sizeof(short)));
        var history2 = (int)BinaryPrimitives.ReadInt16BigEndian(
            data.Slice(InitialHistory2Offset, sizeof(short)));
        var samples = new short[header.SampleCount];
        var sampleIndex = 0;
        var encoded = data[HeaderSize..];

        for (var frameOffset = 0;
             frameOffset < encoded.Length && sampleIndex < samples.Length;
             frameOffset += FrameSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(SamplesPerFrame, samples.Length - sampleIndex);
            DecodeFrame(encoded.Slice(frameOffset, FrameSize), coefficients,
                ref history1, ref history2, samples.AsSpan(sampleIndex, count));
            sampleIndex += count;
        }

        return samples;
    }

    public static AudioConvertResult ConvertToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertBytesToWav(data, outputStem, outputDirectory, [], cancellationToken);
    }

    /// <summary>Reads table metadata from a bounded cursor. Decoder admission still checks every frame.</summary>
    internal static WiiDspAudioProbeResult ReadProfileHeader(Stream input, CancellationToken token)
    {
        var available = input.Length - input.Position;
        Span<byte> raw = stackalloc byte[HeaderSize + 1];
        ReadExactlyCancellable(input, raw, token);
        if (!TryReadStreamHeader(raw[..HeaderSize], available, out var header) ||
            raw[HeaderSize] != raw[InitialPredictorScaleOffset + 1] || raw[HeaderSize] >> 4 > 7)
        {
            throw new InvalidDataException(InvalidStreamMessage);
        }

        return ToProbe(header);
    }

    /// <summary>
    ///     Whether a file's first bytes are a stream header that agrees with the file's length and with the first
    ///     frame's predictor/scale byte. The other frames are not read, so
    ///     <see cref="Probe(ReadOnlySpan{byte}, CancellationToken)" /> still decides.
    /// </summary>
    /// <param name="prefix">The file's first bytes; the header and the first frame's first byte are needed.</param>
    /// <param name="length">The file's length.</param>
    /// <returns>True for such a header.</returns>
    internal static bool HasStreamHeader(ReadOnlySpan<byte> prefix, long length) =>
        prefix.Length > HeaderSize && TryReadStreamHeader(prefix[..HeaderSize], length, out _) &&
        prefix[HeaderSize] == prefix[InitialPredictorScaleOffset + 1] && prefix[HeaderSize] >> 4 <= 7;

    internal static bool IsPlainOutputStem(string stem)
        => !string.IsNullOrWhiteSpace(stem) && stem is not ("." or "..") &&
           stem.IndexOfAny(['/', '\\', ':', '"', '<', '>', '|', '*', '?']) < 0 &&
           stem.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool TryReadHeader(ReadOnlySpan<byte> data, out DspHeader header)
    {
        header = default;
        if (data.Length < HeaderSize + FrameSize)
        {
            return false;
        }

        return TryReadStreamHeader(data[..HeaderSize], data.Length, out header)
               && data[HeaderSize] == data[InitialPredictorScaleOffset + 1];
    }

    private static bool TryReadStreamHeader(ReadOnlySpan<byte> data, long? sourceLength, out DspHeader header)
    {
        header = default;
        if (data.Length < HeaderSize)
        {
            return false;
        }

        var rawSampleCount = BinaryPrimitives.ReadUInt32BigEndian(data);
        var rawNibbleCount = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
        var rawSampleRate = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4));
        var loopFlag = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0x0C, 2));
        var format = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0x0E, 2));
        if (rawSampleCount == 0
            || rawSampleCount > int.MaxValue
            || rawSampleRate is < 4_000 or > 192_000
            || loopFlag > 1
            || format != 0)
        {
            return false;
        }

        var sampleCount = (int)rawSampleCount;
        var frameCount = ((long)sampleCount + SamplesPerFrame - 1) / SamplesPerFrame;
        var expectedNibbleCount = frameCount * FrameSize * 2;
        var encodedByteCount = frameCount * FrameSize;
        if (rawNibbleCount != expectedNibbleCount
            || (sourceLength.HasValue && sourceLength.Value != HeaderSize + encodedByteCount))
        {
            return false;
        }

        var initialPredictorScale = BinaryPrimitives.ReadUInt16BigEndian(
            data.Slice(InitialPredictorScaleOffset, sizeof(ushort)));
        if (initialPredictorScale > byte.MaxValue)
        {
            return false;
        }

        header = new DspHeader(sampleCount, (int)rawSampleRate, loopFlag != 0);
        return true;
    }

    private readonly record struct DspHeader(int SampleCount, int SampleRate, bool IsLooping);
}

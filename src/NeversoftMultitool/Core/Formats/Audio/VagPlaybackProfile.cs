namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Admits only the complete headered interpretation already decoded as mono by the legacy VAG converter.</summary>
/// <param name="DataSize">The original declared encoded payload extent, including an ignored partial final block.</param>
/// <param name="SampleRate">The original accepted positive rate, without a preview override.</param>
/// <remarks>No source version or channel flag is interpreted or claimed verified. Raw, stereo and KVAG routes remain separate.</remarks>
internal readonly record struct VagPlaybackProfile(int DataSize, int SampleRate)
{
    /// <summary>The unchanged legacy VAGp header extent in bytes.</summary>
    internal const int HeaderSize = 48;

    /// <summary>Checks the existing header and complete encoded extent without scanning or decoding the payload.</summary>
    /// <param name="prefix">The borrowed original bytes; an incomplete or unparsed header is unsupported.</param>
    /// <param name="encodedLength">The complete immutable input length, not merely the prefix length.</param>
    /// <param name="profile">The admitted legacy mono interpretation, otherwise the default value.</param>
    /// <returns>False for other legacy layouts, no complete block or a conservative PCM bound requiring the old conversion path.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The complete encoded length is negative.</exception>
    /// <exception cref="InvalidDataException">A parsed header declares a payload beyond the complete input.</exception>
    internal static bool TryRead(ReadOnlySpan<byte> prefix, long encodedLength, out VagPlaybackProfile profile)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(encodedLength);
        profile = default;
        if (!VagDecoder.TryReadPlaybackHeader(prefix, out var dataSize, out var sampleRate))
        {
            return false;
        }
        if (encodedLength < HeaderSize || dataSize > encodedLength - HeaderSize)
        {
            throw new InvalidDataException($"VAG payload is truncated: header declares {dataSize} bytes, but only {Math.Max(0, encodedLength - HeaderSize)} bytes are available.");
        }
        var completeBlocks = dataSize / SpuAdpcm.BlockSize;
        if (completeBlocks == 0 || (long)completeBlocks * SpuAdpcm.SamplesPerBlock * sizeof(short) > Array.MaxLength)
        {
            return false;
        }
        profile = new VagPlaybackProfile(dataSize, sampleRate);
        return true;
    }
}

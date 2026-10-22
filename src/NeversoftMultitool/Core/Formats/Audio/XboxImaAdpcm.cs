using SharedXboxImaAdpcm = Slfx77.Multitool.Media.Audio.XboxImaAdpcm;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Compatibility facade for the canonical Shared Xbox IMA ADPCM block codec.</summary>
/// <remarks>Retains the public array API, complete-header admission, original block diagnostics and ignored
/// incomplete tail. Stereo uses both headers followed by alternating four-byte payload words.</remarks>
public static class XboxImaAdpcm
{
    /// <summary>WAVE_FORMAT_XBOX_ADPCM.</summary>
    public const int FormatTag = SharedXboxImaAdpcm.FormatTag;
    /// <summary>Encoded bytes per channel per block.</summary>
    public const int BlockAlignPerChannel = SharedXboxImaAdpcm.BlockAlignPerChannel;
    /// <summary>Frames per complete block.</summary>
    public const int SamplesPerBlock = SharedXboxImaAdpcm.SamplesPerBlock;

    /// <summary>Returns exact PCM16 for all complete blocks; ignores an incomplete trailing block.</summary>
    public static short[] Decode(ReadOnlySpan<byte> data, int channels) => Decode(data, channels, 0);

    /// <summary>Retains the original bounded-window API and absolute block identity.</summary>
    internal static short[] Decode(ReadOnlySpan<byte> data, int channels, int firstBlockIndex)
    {
        ValidateHeaders(data, channels, firstBlockIndex);
        var count = checked(data.Length / (BlockAlignPerChannel * channels) * SamplesPerBlock * channels);
        var samples = new short[count];
        SharedXboxImaAdpcm.DecodeBlocks(data, channels, samples, firstBlockIndex);
        return samples;
    }

    /// <summary>Validates every complete block before the existing converter allocates PCM or opens output.</summary>
    internal static void ValidateHeaders(ReadOnlySpan<byte> data, int channels, int firstBlockIndex) =>
        SharedXboxImaAdpcm.ValidateHeaders(data, channels, firstBlockIndex);
}

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>The original ADX header interpretation, shared with the bounded PCM producer after existing validation.</summary>
internal sealed class AdxHeader
{
    /// <summary>Original encoding identifier, accepted only as type 3 by conversion.</summary>
    public byte Encoding { get; init; }
    /// <summary>Original encoded bytes per channel block, including its signed scale word.</summary>
    public byte BlockSize { get; init; }
    /// <summary>Original encoded sample width, accepted only as four bits.</summary>
    public byte BitsPerSample { get; init; }
    /// <summary>Original independent channel count, from one through 255 after validation.</summary>
    public byte ChannelCount { get; init; }
    /// <summary>Original positive sample rate.</summary>
    public int SampleRate { get; init; }
    /// <summary>Original declared decoded samples per channel.</summary>
    public int TotalSamples { get; init; }
    /// <summary>Original highpass frequency used by the unchanged coefficient calculation.</summary>
    public int HighpassFrequency { get; init; }
    /// <summary>Absolute encoded data start, retaining the copyright-offset-plus-four interpretation.</summary>
    public int DataOffset { get; init; }
}

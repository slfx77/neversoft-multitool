namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>Validated STRM metadata; encoded block lengths are per channel and sample counts are frames.</summary>
/// <param name="WaveType">The shared Nitro sample encoding.</param>
/// <param name="Loops">Whether the source declares looping; export does not add a sampler loop.</param>
/// <param name="Channels">The mono or stereo channel count.</param>
/// <param name="SampleRate">Frames per second.</param>
/// <param name="SampleCount">Total declared frames.</param>
/// <param name="DataOffset">Absolute offset of the first channel block.</param>
/// <param name="BlockCount">Total blocks per channel, including the final block.</param>
/// <param name="BlockLength">Encoded bytes per channel in an ordinary block.</param>
/// <param name="SamplesPerBlock">Frames in an ordinary block.</param>
/// <param name="LastBlockLength">Encoded bytes per channel in the final block.</param>
/// <param name="LastBlockSamples">Frames in the final block.</param>
internal readonly record struct StrmHeader(
    NitroWaveType WaveType,
    bool Loops,
    int Channels,
    int SampleRate,
    int SampleCount,
    int DataOffset,
    int BlockCount,
    int BlockLength,
    int SamplesPerBlock,
    int LastBlockLength,
    int LastBlockSamples);

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>Validated SWAV interpretation without retaining encoded payload bytes.</summary>
/// <param name="WaveType">Original Nitro sample encoding.</param>
/// <param name="Loops">Original looping flag, retained without adding sampler metadata.</param>
/// <param name="SampleRate">Positive authored mono sample rate.</param>
/// <param name="LoopStartWords">Original loop-start count in four-byte words.</param>
/// <param name="LoopLengthWords">Original loop-length count in four-byte words.</param>
/// <param name="DataOffset">Absolute encoded payload offset following the selected DATA block's wave information.</param>
/// <param name="PayloadBytes">Exactly the payload extent declared by the DATA block and loop word identity.</param>
internal readonly record struct SwavHeader(NitroWaveType WaveType, bool Loops, int SampleRate,
    int LoopStartWords, int LoopLengthWords, int DataOffset, int PayloadBytes)
{
    /// <summary>Exact mono sample count, excluding ADPCM's predictor header and any incomplete PCM16 word.</summary>
    internal long SampleCount => WaveType switch
    {
        NitroWaveType.Pcm8 => PayloadBytes,
        NitroWaveType.Pcm16 => PayloadBytes / 2,
        _ => Math.Max(0L, PayloadBytes - (long)NitroAdpcm.HeaderSize) * 2
    };
}

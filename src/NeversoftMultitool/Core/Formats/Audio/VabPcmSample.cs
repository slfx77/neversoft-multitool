namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Decoded sample data; loop bounds are -1 for one-shot samples.</summary>
public sealed record VabPcmSample(short[] Samples, int LoopStart, int LoopEnd)
{
    public bool Loops => LoopStart >= 0;
}

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     The parsed <c>fmt </c>/<c>data</c> pair of a RIFF/WAVE container.
/// </summary>
/// <param name="FormatTag">wFormatTag: 1 = PCM, 0x0069 = Xbox ADPCM.</param>
/// <param name="AvgBytesPerSec">
///     nAvgBytesPerSec as stored. NOT trustworthy as a byte rate — THUG2 PC
///     <c>.snd</c> files repurpose this field to carry the DECODED byte count.
/// </param>
/// <param name="SamplesPerBlock">
///     wSamplesPerBlock, or 0 when the fmt chunk does not declare at least two extension bytes.
/// </param>
public readonly record struct RiffWaveInfo(
    int FormatTag,
    int Channels,
    int SampleRate,
    int AvgBytesPerSec,
    int BlockAlign,
    int BitsPerSample,
    int SamplesPerBlock,
    int DataOffset,
    int DataLength);

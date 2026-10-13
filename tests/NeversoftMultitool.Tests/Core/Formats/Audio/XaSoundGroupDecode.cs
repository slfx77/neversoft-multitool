namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Calls the real XA kernel without reproducing its decoding arithmetic.</summary>
/// <param name="data">Borrowed encoded bytes containing a complete sound group.</param>
/// <param name="offset">The group's starting byte offset within the supplied span.</param>
/// <param name="history">The caller-owned predictor matrix updated by the kernel.</param>
/// <param name="isStereo">Whether the kernel emits interleaved stereo or mono samples.</param>
/// <param name="output">The caller-owned sample list to append to.</param>
internal delegate void XaSoundGroupDecode(ReadOnlySpan<byte> data, int offset, double[,] history,
    bool isStereo, List<short> output);

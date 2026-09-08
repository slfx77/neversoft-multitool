namespace NeversoftMultitool.Core.Formats.Audio;

internal delegate bool AudioPcmTranscoder(
    string inputPath, string outputPath, out string error, CancellationToken cancellationToken);

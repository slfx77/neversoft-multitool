namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsAdpcmBook(
    int Order,
    int PredictorCount,
    IReadOnlyList<short> Coefficients);

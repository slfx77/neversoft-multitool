namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsRenderedLoop(
    int StartSampleFrame,
    int EndSampleFrameExclusive,
    string Basis);

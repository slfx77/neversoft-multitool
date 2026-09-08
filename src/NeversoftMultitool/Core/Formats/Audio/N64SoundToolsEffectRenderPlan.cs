namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsEffectRenderPlan(
    int OutputSampleFrameCount,
    string Termination,
    N64SoundToolsRenderedLoop? Loop);

namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record SmafAudioManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    byte[] OriginalSmaf,
    SmafFile Score,
    SmafPortableFmRenderer.Result Render,
    string Policy,
    IReadOnlyList<int> AttackSamples,
    IReadOnlyList<int> DecaySamples,
    IReadOnlyList<int> ReleaseSamples);

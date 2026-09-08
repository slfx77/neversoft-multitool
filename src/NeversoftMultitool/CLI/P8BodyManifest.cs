using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8BodyManifest(
    string Source,
    string SourceSha256,
    string CacheMode,
    P8BodyData Data,
    IReadOnlyList<string> Limitations);

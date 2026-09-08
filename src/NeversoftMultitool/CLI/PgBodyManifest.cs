using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgBodyManifest(
    int SchemaVersion,
    string Source,
    string SourceSha256,
    PgBodySourceProfile Profile,
    PgBodyData Data,
    IReadOnlyList<string> Limitations);

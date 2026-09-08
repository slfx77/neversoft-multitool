namespace NeversoftMultitool.CLI;

internal sealed record ThawGraphBundleManifest(
    string Source,
    string JoinedSha256,
    int JoinedBytes,
    IReadOnlyList<ThawGraphMemberSummary> Members,
    string Limitations,
    string? Profile = null,
    string? LoaderSha256 = null,
    int? LanguageCode = null,
    IReadOnlyList<int?>? ResourceKeys = null);

using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThawGraphMemberManifest(
    ThawGraphMemberSummary Member,
    ThawGraphFile Graph,
    IReadOnlyDictionary<int, string> NodeFiles,
    string Limitations);

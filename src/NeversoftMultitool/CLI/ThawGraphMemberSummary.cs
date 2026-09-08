namespace NeversoftMultitool.CLI;

internal sealed record ThawGraphMemberSummary(
    int Index,
    long Offset,
    long Size,
    string Sha256,
    bool Complete,
    string? UnsupportedReason,
    int DeclaredRoots,
    int DeclaredNodes,
    string OriginalFile,
    string GraphFile);

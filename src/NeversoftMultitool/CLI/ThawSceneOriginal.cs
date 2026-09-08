namespace NeversoftMultitool.CLI;

internal sealed record ThawSceneOriginal(
    int MemberIndex,
    long Offset,
    long Size,
    string Sha256,
    string OriginalFile,
    string GraphFile);

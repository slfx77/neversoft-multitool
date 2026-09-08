namespace NeversoftMultitool.CLI;

internal sealed record ThawAnimationOriginal(
    int MemberIndex,
    long Offset,
    long Size,
    string Sha256,
    string OriginalFile,
    string GraphFile);

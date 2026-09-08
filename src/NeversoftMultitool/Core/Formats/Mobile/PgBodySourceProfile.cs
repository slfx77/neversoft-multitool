namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodySourceProfile(
    string SourceRevisionSha256,
    int ResourceBase,
    int AngleBits,
    int FrameBytes,
    PgSceneSourceMethod Loader,
    PgSceneSourceMethod Evaluator);

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyClip(
    int Offset,
    int Length,
    string Sha256,
    int Flags,
    int Mode,
    int DurationUnits50Ms,
    int SpeedCoefficient,
    IReadOnlyList<PgBodyKey> Keys,
    bool Nonmonotonic);

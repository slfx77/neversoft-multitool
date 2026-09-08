namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyPose(int Index, int Offset, string Sha256, IReadOnlyList<PgBodyJointCode> Codes);

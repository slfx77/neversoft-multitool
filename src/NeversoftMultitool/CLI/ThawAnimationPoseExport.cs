using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThawAnimationPoseExport(int Ordinal, string Png, string RgbaSha256, ThawSkaterPose Pose);

using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgAnimationFrame(int Order, string File, string RgbaSha256, PgPoseRenderPlan Render);

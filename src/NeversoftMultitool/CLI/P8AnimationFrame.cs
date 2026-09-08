using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record P8AnimationFrame(int Order, string File, string RgbaSha256, P8PoseRenderPlan Render);

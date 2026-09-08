using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Mesh.N64;

internal sealed record N64AnimatedModelPlan(
    N64CompressedAnimationBank Animations,
    N64GeometryBindingPlan Geometry);

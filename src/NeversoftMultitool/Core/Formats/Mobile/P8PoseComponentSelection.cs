namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseComponentSelection(
    int Component,
    int Part,
    int Length,
    int Bend,
    int Extent,
    int Angle16,
    IReadOnlyList<int> Center,
    int? Variant,
    int MetricError,
    int? Orientation,
    int? Cell,
    P8BodyOrientation? Rotation,
    int? X,
    int? Y);

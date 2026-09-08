namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8BodyComponent(
    int Index,
    int Offset,
    int Part,
    int Flags,
    P8BodyJointPair Direction,
    P8BodyJointPair? Bend,
    P8BodyJointPair? Extent);

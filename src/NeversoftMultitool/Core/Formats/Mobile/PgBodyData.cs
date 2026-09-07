using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyData(string Package, int ResourceBase, IReadOnlyList<PgBodyResource> Resources,
    IReadOnlyList<PgBodyJoint> Joints, int AngleBits, int FrameBytes, int RadialBits, IReadOnlyList<PgBodyPose> Poses,
    IReadOnlyList<int> ClipOffsets, IReadOnlyList<PgBodyClip> Clips, IReadOnlyList<PgBodyComponent> Components,
    IReadOnlyList<PgBodyGroup> Groups, IReadOnlyList<PgBodyAtlas> Atlases, IReadOnlyList<PgBodyOrder> Orders,
    IReadOnlyList<PgBodyOrderTransitions> OrderTransitions);
public sealed record PgBodyResource(int ResourceId, string? Archive, long? ArchiveOffset, int Length, string Sha256,
    [property: JsonIgnore] byte[] Bytes);
public sealed record PgBodyJoint(int Index, int Parent, int Mirror, int Maximum, int? ExplicitIndex, int? RadialOffset, int RadialBits);
public sealed record PgBodyPose(int Index, int Offset, string Sha256, IReadOnlyList<PgBodyJointCode> Codes);
public sealed record PgBodyJointCode(int Joint, int Angle, int Radial);
public sealed record PgBodyClip(int Offset, int Length, string Sha256, int Flags, int Mode, int DurationUnits50Ms,
    int SpeedCoefficient, IReadOnlyList<PgBodyKey> Keys, bool Nonmonotonic);
public sealed record PgBodyKey(int Index, int Offset, int Pose, int Phase, string Selectors);
public sealed record PgBodyComponent(int Index, int Offset, int Part, int Flags, IReadOnlyList<int[]> Pairs);
public sealed record PgBodyGroup(int Part, int MetricOffset, int UnusedSecondOffset, int Count);
public sealed record PgBodyAtlas(int Part, int Variant, int MetricOffset, int Rotations, int CellCount,
    int Length, int Bend, int Extent, int Mirror, int RecordOffset, int ImageOffset, int EncodedLength,
    IReadOnlyList<int[]> Rectangles, IReadOnlyList<PgBodyCell> Cells, int Width, int Height, int Colors,
    string Mode, bool Transparent, string RgbaSha256, int CellWidth, [property: JsonIgnore] byte[] Pixels);
public sealed record PgBodyCell(int Index, int Width, int Height, string RgbaSha256, [property: JsonIgnore] byte[] Pixels);
public sealed record PgBodyOrder(int Index, IReadOnlyList<int> Components);
public sealed record PgBodyOrderTransitions(int Clip, IReadOnlyList<int[]> Records);
public sealed record PgBodySourceProfile(string SourceRevisionSha256, int ResourceBase, int AngleBits, int FrameBytes,
    PgSceneSourceMethod Loader, PgSceneSourceMethod Evaluator);
